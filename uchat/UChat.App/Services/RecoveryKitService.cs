using System;
using System.IO;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace UChat.App.Services;

public static class RecoveryKitService
{
    public static void Save(
        Stream destination,
        string username,
        string accountId,
        string[] recoveryCodes)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(recoveryCodes);

        if (recoveryCodes.Length != 24)
        {
            throw new ArgumentException(
                "Recovery Kit must contain exactly 24 codes.");
        }

        using var document = new PdfDocument();

        document.Info.Title = "UChat Recovery Kit";
        document.Info.Author = "UChat";
        document.Info.Subject = "Confidential account recovery";

        var page = document.AddPage();
        page.Size = PdfSharp.PageSize.A4;

        using (var gfx = XGraphics.FromPdfPage(page))
        {
            var width = page.Width.Point;
            var height = page.Height.Point;

            var dark = Brush(19, 14, 31);
            var purple = Brush(124, 58, 237);
            var muted = Brush(117, 104, 136);
            var lavender = Brush(244, 240, 252);
            var pale = Brush(250, 248, 254);
            var white = XBrushes.White;

            var border = new XPen(
                XColor.FromArgb(231, 223, 245),
                0.7);

            var title = new XFont(
                "Arial", 30, XFontStyleEx.Bold);

            var brand = new XFont(
                "Arial", 23, XFontStyleEx.Bold);

            var heading = new XFont(
                "Arial", 17, XFontStyleEx.Bold);

            var account = new XFont(
                "Arial", 15, XFontStyleEx.Bold);

            var body = new XFont(
                "Arial", 10);

            var small = new XFont(
                "Arial", 9);

            var label = new XFont(
                "Arial", 10, XFontStyleEx.Bold);

            var codeFont = new XFont(
                "Courier New", 8.6,
                XFontStyleEx.Bold);

            // Brand header.
            gfx.DrawRectangle(
                dark, 0, 0, width, 160);

            gfx.DrawEllipse(
                Brush(36, 24, 62),
                width - 160, -115, 230, 230);

            gfx.DrawEllipse(
                Brush(56, 32, 93),
                width - 125, -80, 160, 160);

            gfx.DrawRoundedRectangle(
                purple,
                new XRect(34, 28, 42, 42),
                new XSize(14, 14));

            // Vector logo without special font glyphs.
            var star = new XPoint[16];

            for (var i = 0; i < star.Length; i++)
            {
                var angle =
                    -Math.PI / 2 + i * Math.PI / 8;

                var radius = i % 2 == 0 ? 14 : 6;

                star[i] = new XPoint(
                    55 + Math.Cos(angle) * radius,
                    49 + Math.Sin(angle) * radius);
            }

            gfx.DrawPolygon(
                white, star, XFillMode.Winding);

            gfx.DrawString(
                "UChat", brand, white, 88, 56);

            gfx.DrawString(
                "Recovery Kit", title, white, 34, 111);

            gfx.DrawString(
                "YOUR ACCOUNT. ALWAYS IN YOUR HANDS.",
                label,
                Brush(196, 181, 253),
                35, 136);

            gfx.DrawRectangle(
                purple, 0, 160, width, 5);

            // Account information.
            gfx.DrawRoundedRectangle(
                lavender,
                new XRect(34, 184, width - 68, 75),
                new XSize(12, 12));

            gfx.DrawString(
                "ACCOUNT INFORMATION",
                label, purple, 49, 205);

            gfx.DrawString(
                $"@{username}",
                account, dark, 49, 226);

            gfx.DrawString(
                $"Account ID: {accountId}",
                small, muted, 49, 245);

            gfx.DrawString(
                DateTime.UtcNow.ToString(
                    "yyyy-MM-dd HH:mm") + " UTC",
                small,
                muted,
                new XRect(width - 230, 193, 180, 20),
                XStringFormats.CenterRight);

            // Recovery codes.
            gfx.DrawString(
                "24 one-time recovery codes",
                heading, dark, 34, 289);

            gfx.DrawString(
                "Keep this document in a safe and private place.",
                body, muted, 34, 306);

            const double gap = 11;

            var columnWidth =
                (width - 68 - gap) / 2;

            for (var i = 0; i < recoveryCodes.Length; i++)
            {
                var column = i / 12;
                var row = i % 12;

                var x = 34 +
                    column * (columnWidth + gap);

                var y = 320 + row * 32;

                gfx.DrawRoundedRectangle(
                    border,
                    row % 2 == 0 ? lavender : pale,
                    new XRect(
                        x, y, columnWidth, 27),
                    new XSize(5, 5));

                gfx.DrawString(
                    $"{i + 1:D2}",
                    label,
                    purple,
                    x + 8, y + 17);

                gfx.DrawString(
                    recoveryCodes[i],
                    codeFont,
                    dark,
                    x + 29, y + 17);
            }

            // Confidentiality notice.
            gfx.DrawRoundedRectangle(
                lavender,
                new XRect(
                    34, 717, width - 68, 78),
                new XSize(10, 10));

            gfx.DrawRectangle(
                purple, 34, 727, 4, 58);

            gfx.DrawString(
                "KEEP THIS DOCUMENT PRIVATE",
                label, purple, 49, 739);

            gfx.DrawString(
                "Each recovery code can only be used once.",
                body, dark, 49, 756);

            gfx.DrawString(
                "Generating new codes invalidates all previous codes.",
                body, dark, 49, 771);

            gfx.DrawString(
                "Never share this document with anyone.",
                body, dark, 49, 786);

            // Footer.
            gfx.DrawLine(
                border,
                34, height - 30,
                width - 34, height - 30);

            gfx.DrawString(
                "UChat / Account Security",
                small, muted,
                34, height - 14);

            gfx.DrawString(
                "CONFIDENTIAL / 01",
                small,
                purple,
                new XRect(
                    width - 190,
                    height - 28,
                    156, 20),
                XStringFormats.CenterRight);
        }

        document.Save(destination, false);
    }

    private static XSolidBrush Brush(
        int r, int g, int b)
    {
        return new XSolidBrush(
            XColor.FromArgb(r, g, b));
    }
}
