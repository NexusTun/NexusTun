using ServiceLib;
using SkiaSharp;
using ZXing;

namespace NexusTun.Core;

public static class ScreenshotQr
{
    public const int MaxBytes = 24 * 1024 * 1024;
    public static bool Fits(int width, int height) => width is > 0 and <= 12000 && height is > 0 and <= 12000 &&
        (long)width * height <= 24000000;

    public static string? ReadFile(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > MaxBytes) return null;
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return Read(bytes);
    }

    public static string? Read(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) return null;
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec == null || !Fits(codec.Info.Width, codec.Info.Height)) return null;
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap == null) return null;
        var reader = new ZXing.SkiaSharp.BarcodeReader { AutoRotate = true };
        reader.Options.PossibleFormats = [BarcodeFormat.QR_CODE];
        reader.Options.TryHarder = true;
        reader.Options.TryInverted = true;
        var value = reader.Decode(bitmap)?.Text?.Trim();
        return Supported(value) ? value : null;
    }

    internal static bool Supported(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Any(char.IsControl)) return false;
        if (Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "http" or "https")
            return url.Host.Length != 0 && url.UserInfo.Length == 0;
        return Global.ProtocolShares.Values.Concat([Global.Hysteria2ProtocolShare, Global.NaiveHttpsProtocolShare,
            Global.NaiveQuicProtocolShare, Global.SOCKS5Protocol, Global.SOCKS4Protocol])
            .Any(prefix => text.Length > prefix.Length && text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
}
