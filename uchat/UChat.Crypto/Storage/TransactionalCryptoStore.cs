using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace UChat.Crypto.Storage;

[SupportedOSPlatform("windows")]
public sealed class TransactionalCryptoStore
{
    private readonly string _connectionString;
    private readonly byte[] _scope;

    public TransactionalCryptoStore(
        string accountId,
        string serverId,
        string? rootDirectory = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);

        _scope = SHA256.HashData(
            Encoding.UTF8.GetBytes(
                $"UChat.TransactionalCrypto.v1:{serverId.Length}:{serverId}:{accountId}"));

        var directory = Path.Combine(
            rootDirectory ?? Path.Combine(
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                "UChat",
                "Crypto",
                "Transactional"),
            Convert.ToHexString(_scope));

        Directory.CreateDirectory(directory);

        _connectionString =
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(
                    directory, "crypto.db"),

                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
                DefaultTimeout = 30
            }.ToString();

        using var connection = Open();

        using var command = connection.CreateCommand();

        command.CommandText = """
            CREATE TABLE IF NOT EXISTS CryptoRecords
            (
                RecordKey TEXT NOT NULL PRIMARY KEY,
                ProtectedValue BLOB NOT NULL
            );
            """;

        command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection =
            new SqliteConnection(_connectionString);

        try
        {
            connection.Open();

            using var command =
                connection.CreateCommand();

            command.CommandText = """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = FULL;
                PRAGMA secure_delete = ON;
                """;

            command.ExecuteNonQuery();

            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public T Execute<T>(
        Func<CryptoTransaction, T> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        using var connection = Open();

        using var transaction =
            connection.BeginTransaction(deferred: false);

        var context = new CryptoTransaction(
            connection, transaction, _scope);

        try
        {
            var result = operation(context);

            transaction.Commit();

            return result;
        }
        finally
        {
            context.Close();
        }
    }

    public sealed class CryptoTransaction
    {
        private readonly SqliteConnection _connection;
        private readonly SqliteTransaction _transaction;
        private readonly byte[] _scope;

        private bool _closed;

        internal CryptoTransaction(
            SqliteConnection connection,
            SqliteTransaction transaction,
            byte[] scope)
        {
            _connection = connection;
            _transaction = transaction;
            _scope = scope;
        }

        internal void Close() => _closed = true;

        private SqliteCommand Command(
            string sql,
            string key)
        {
            ObjectDisposedException.ThrowIf(
                _closed, this);

            ArgumentException.ThrowIfNullOrWhiteSpace(key);

            var command = _connection.CreateCommand();

            command.Transaction = _transaction;
            command.CommandText = sql;

            command.Parameters.AddWithValue(
                "$key", key);

            return command;
        }

        private byte[] Entropy(string key)
        {
            var keyBytes = Encoding.UTF8.GetBytes(key);

            var input =
                new byte[_scope.Length + keyBytes.Length];

            _scope.CopyTo(input, 0);
            keyBytes.CopyTo(input, _scope.Length);

            return SHA256.HashData(input);
        }

        public byte[]? Load(string key)
        {
            using var command = Command(
                """
                SELECT ProtectedValue
                FROM CryptoRecords
                WHERE RecordKey = $key;
                """,
                key);

            if (command.ExecuteScalar() is not byte[] data)
                return null;

            try
            {
                return ProtectedData.Unprotect(
                    data,
                    Entropy(key),
                    DataProtectionScope.CurrentUser);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }

        public bool Exists(string key)
        {
            using var command = Command(
                """
                SELECT EXISTS(
                    SELECT 1
                    FROM CryptoRecords
                    WHERE RecordKey = $key
                );
                """,
                key);

            return Convert.ToInt64(
                command.ExecuteScalar()) == 1;
        }

        public void Save(string key, byte[] value)
        {
            Write(key, value, replace: true);
        }

        public void Insert(string key, byte[] value)
        {
            Write(key, value, replace: false);
        }

        private void Write(
            string key,
            byte[] value,
            bool replace)
        {
            ArgumentNullException.ThrowIfNull(value);

            var encrypted = ProtectedData.Protect(
                value,
                Entropy(key),
                DataProtectionScope.CurrentUser);

            try
            {
                var sql = replace
                    ? """
                      INSERT INTO CryptoRecords
                          (RecordKey, ProtectedValue)
                      VALUES ($key, $value)
                      ON CONFLICT(RecordKey)
                      DO UPDATE SET
                          ProtectedValue = excluded.ProtectedValue;
                      """
                    : """
                      INSERT INTO CryptoRecords
                          (RecordKey, ProtectedValue)
                      VALUES ($key, $value);
                      """;

                using var command = Command(sql, key);

                command.Parameters.Add(
                    "$value",
                    SqliteType.Blob).Value = encrypted;

                command.ExecuteNonQuery();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    encrypted);
            }
        }

        public string[] ListKeys(string prefix)
        {
            using var command = Command(
                """
                SELECT RecordKey
                FROM CryptoRecords
                WHERE substr(RecordKey, 1, length($key)) = $key
                ORDER BY RecordKey;
                """,
                prefix);

            using var reader = command.ExecuteReader();

            var keys = new List<string>();

            while (reader.Read())
                keys.Add(reader.GetString(0));

            return keys.ToArray();
        }

        public bool Delete(string key)
        {
            using var command = Command(
                """
                DELETE FROM CryptoRecords
                WHERE RecordKey = $key;
                """,
                key);

            return command.ExecuteNonQuery() == 1;
        }
    }
}

