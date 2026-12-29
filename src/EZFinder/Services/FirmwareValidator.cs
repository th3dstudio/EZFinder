using System.IO;
using System.IO.Compression;
using EZFinder.Models;

namespace EZFinder.Services;

public sealed record FirmwareValidationResult(bool IsValid, string Message, long RawSizeBytes, int DecompressedSizeBytes = 0);

public static class FirmwareValidator
{
    public const long MaxEsp32OtaSizeBytes = 2_949_120; // 2880 KB app0 partition
    public const int MaxEsp8266SingleStepBytes = 1_028_096;

    public static FirmwareValidationResult ValidateForDevice(string filePath, EzHomeTarget target, string deviceChipFamily)
    {
        if (!target.MatchesArchitecture(deviceChipFamily))
        {
            return new FirmwareValidationResult(
                false,
                $"Architecture mismatch: cannot flash {target.GetDisplayName()} onto {deviceChipFamily}.",
                0);
        }

        if (target.IsEsp32C3())
            return ValidateEsp32C3AppBinary(filePath);

        if (target.IsEsp8266())
            return ValidateEsp8266GzipBinary(filePath);

        return new FirmwareValidationResult(false, "No valid target firmware selected.", 0);
    }

    public static FirmwareValidationResult ValidateEsp8266GzipBinary(string filePath)
    {
        if (!File.Exists(filePath))
            return new FirmwareValidationResult(false, $"File not found: {filePath}", 0);

        var fileName = Path.GetFileName(filePath);
        byte[] gzBytes = File.ReadAllBytes(filePath);
        if (gzBytes.Length < 1024)
            return new FirmwareValidationResult(false, $"{fileName} is too small ({gzBytes.Length} bytes).", gzBytes.Length);

        if (gzBytes[0] != 0x1F || gzBytes[1] != 0x8B)
            return new FirmwareValidationResult(false, $"{fileName} is not a valid gzip (.bin.gz) image.", gzBytes.Length);

        byte[] dec;
        try
        {
            using var ms = new MemoryStream(gzBytes);
            using var gz = new GZipStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            gz.CopyTo(outMs);
            dec = outMs.ToArray();
        }
        catch (Exception ex)
        {
            return new FirmwareValidationResult(false, $"{fileName} failed gzip decompression: {ex.Message}", gzBytes.Length);
        }

        if (dec.Length < 16 || dec[0] != 0xE9)
            return new FirmwareValidationResult(false, $"{fileName} inner binary missing ESP magic byte 0xE9.", gzBytes.Length, dec.Length);

        byte flashMode = dec[2];
        int flashSizeId = (dec[3] >> 4) & 0x0F;
        if (flashMode != 3)
            return new FirmwareValidationResult(false, $"{fileName} flash mode is {flashMode}, expected DOUT (3) for ESP8266 EZHome.", gzBytes.Length, dec.Length);

        if (flashSizeId != 2)
            return new FirmwareValidationResult(false, $"{fileName} flash size id is {flashSizeId}, expected 1MB (2) for ESP8266 EZHome.", gzBytes.Length, dec.Length);

        return new FirmwareValidationResult(
            true,
            $"Valid ESP8266 DOUT 1MB image ({gzBytes.Length:N0} B gz / {dec.Length:N0} B raw).",
            gzBytes.Length,
            dec.Length);
    }

    public static FirmwareValidationResult ValidateEsp32C3AppBinary(string filePath)
    {
        if (!File.Exists(filePath))
            return new FirmwareValidationResult(false, $"File not found: {filePath}", 0);

        var fileName = Path.GetFileName(filePath);
        if (fileName.Contains("factory", StringComparison.OrdinalIgnoreCase))
            return new FirmwareValidationResult(false, "Factory images (.factory.bin) cannot be uploaded via Web UI OTA. Use EZPlugV2.bin.", new FileInfo(filePath).Length);

        byte[] data = File.ReadAllBytes(filePath);
        if (data.Length < 32 || data[0] != 0xE9)
            return new FirmwareValidationResult(false, $"{fileName} missing ESP32 image magic byte 0xE9.", data.Length);

        if (data.Length > MaxEsp32OtaSizeBytes)
            return new FirmwareValidationResult(false, $"{fileName} ({data.Length:N0} B) exceeds ESP32-C3 OTA partition limit ({MaxEsp32OtaSizeBytes:N0} B).", data.Length);

        ushort chipId = (ushort)(data[12] | (data[13] << 8));
        if (chipId != 5)
            return new FirmwareValidationResult(false, $"{fileName} chip_id is {chipId}, expected ESP32-C3 (5).", data.Length);

        return new FirmwareValidationResult(
            true,
            $"Valid ESP32-C3 OTA image ({data.Length:N0} B, chip_id=5).",
            data.Length,
            data.Length);
    }
}
