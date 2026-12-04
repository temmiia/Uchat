using System;
using System.IO;
using Avalonia.Media.Imaging;
using QRCoder;

namespace UChat.App.Services;

public static class TwoFactorQrService
{
    public static Bitmap Create(string otpauthUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            otpauthUri);

        using var generator = new QRCodeGenerator();

        using var data = generator.CreateQrCode(
            otpauthUri,
            QRCodeGenerator.ECCLevel.M);

        using var qrCode = new PngByteQRCode(data);

        var bytes = qrCode.GetGraphic(10);

        using var stream = new MemoryStream(bytes);

        return new Bitmap(stream);
    }
}
