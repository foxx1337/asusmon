using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AsusMon.Ddc;

internal static unsafe partial class WindowsHdr
{
    private const uint OnlyActivePaths = 2;
    private const int InsufficientBuffer = 122;
    private const uint LegacySupported = 1u << 0;
    private const uint LegacyEnabled = 1u << 1;
    private const uint HdrSupported = 1u << 4;
    private const uint HdrUserEnabled = 1u << 5;
    private const uint ActiveColorModeHdr = 2;

    public static string? EnsureState(string deviceName, bool enabled, out bool changed)
    {
        changed = false;

        if (FindTarget(deviceName, out DisplayEndpoint target) is { } targetError)
        {
            return targetError;
        }

        // Before Windows 11 22H2, Advanced Color only applied to HDR displays.
        // Use the HDR-specific packets on newer Windows so SDR color management is left alone.
        bool legacy = !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);
        int result = GetState(target, legacy, out HdrState state);

        if (result != 0)
        {
            return WindowsError($"Could not read Windows HDR for {deviceName}", result);
        }

        if (enabled && !state.Supported)
        {
            return $"Windows does not report HDR support for {deviceName}.";
        }

        string setting = enabled ? "on" : "off";

        if (state.UserEnabled != enabled)
        {
            HdrRequest request = new()
            {
                Header = new(legacy ? InfoType.SetAdvancedColor : InfoType.SetHdr, (uint)sizeof(HdrRequest), target),
                Value = enabled ? 1u : 0u,
            };
            result = DisplayConfigSetDeviceInfo(&request.Header);

            if (result != 0)
            {
                return WindowsError($"Could not turn Windows HDR {setting} for {deviceName}", result);
            }

            changed = true;
        }
        else if (state.Active == enabled)
        {
            return null;
        }

        long start = Environment.TickCount64;

        do
        {
            result = GetState(target, legacy, out state);

            if (result == 0 && state.UserEnabled == enabled && state.Active == enabled)
            {
                return null;
            }

            Thread.Sleep(100);
        }
        while (Environment.TickCount64 - start < 3000);

        string notConfirmed = $"Windows did not confirm HDR {setting} for {deviceName}";
        return result == 0 ? $"{notConfirmed}." : WindowsError(notConfirmed, result);
    }

    private static int GetState(DisplayEndpoint target, bool legacy, out HdrState state)
    {
        // The legacy packet has the same prefix but no ActiveColorMode field.
        ColorInfo info = new()
        {
            Header = new(
                legacy ? InfoType.GetAdvancedColor : InfoType.GetAdvancedColor2,
                (uint)sizeof(ColorInfo) - (legacy ? sizeof(uint) : 0u),
                target),
        };
        int result = DisplayConfigGetDeviceInfo(&info.Header);

        state = legacy
            ? new((info.Flags & LegacySupported) != 0, (info.Flags & LegacyEnabled) != 0, (info.Flags & LegacyEnabled) != 0)
            : new((info.Flags & HdrSupported) != 0, (info.Flags & HdrUserEnabled) != 0, info.ActiveColorMode == ActiveColorModeHdr);
        return result;
    }

    private static string? FindTarget(string deviceName, out DisplayEndpoint target)
    {
        target = default;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            int result = GetDisplayConfigBufferSizes(OnlyActivePaths, out uint pathCount, out uint modeCount);

            if (result != 0)
            {
                return WindowsError("Could not size the Windows display configuration", result);
            }

            if (pathCount == 0)
            {
                break;
            }

            DisplayPath[] paths = new DisplayPath[pathCount];
            ModeInfo[] modes = new ModeInfo[Math.Max(1u, modeCount)];

            fixed (DisplayPath* pathBuffer = paths)
            fixed (ModeInfo* modeBuffer = modes)
            {
                result = QueryDisplayConfig(OnlyActivePaths, ref pathCount, pathBuffer, ref modeCount, modeBuffer, nint.Zero);
            }

            if (result == InsufficientBuffer)
            {
                continue;
            }

            if (result != 0)
            {
                return WindowsError("Could not query the Windows display configuration", result);
            }

            DisplayEndpoint? match = null;

            foreach (DisplayPath path in paths.AsSpan(0, (int)pathCount))
            {
                SourceName source = new()
                {
                    Header = new(InfoType.GetSourceName, (uint)sizeof(SourceName), path.Source.Endpoint),
                };
                result = DisplayConfigGetDeviceInfo(&source.Header);

                if (result != 0)
                {
                    return WindowsError("Could not identify a Windows display source", result);
                }

                if (!new string(source.Name).Equals(deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (match is not null)
                {
                    return $"Cannot change HDR for {deviceName}: it maps to multiple active displays.";
                }

                match = path.Target.Endpoint;
            }

            if (match is { } endpoint)
            {
                target = endpoint;
                return null;
            }

            break;
        }

        return $"Could not identify an active Windows display for {deviceName}.";
    }

    private static string WindowsError(string message, int error) =>
        $"{message} (Windows error {error}: {new Win32Exception(error).Message.TrimEnd('.')}).";

    private readonly record struct HdrState(bool Supported, bool UserEnabled, bool Active);

    private enum InfoType : uint
    {
        GetSourceName = 1,
        GetAdvancedColor = 9,
        SetAdvancedColor = 10,
        GetAdvancedColor2 = 15,
        SetHdr = 16,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayEndpoint
    {
        public uint AdapterIdLowPart;
        public int AdapterIdHighPart;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader(InfoType type, uint size, DisplayEndpoint endpoint)
    {
        public InfoType Type = type;
        public uint Size = size;
        public DisplayEndpoint Endpoint = endpoint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SourceName
    {
        public DeviceInfoHeader Header;
        public fixed char Name[32];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ColorInfo
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
        public uint ActiveColorMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HdrRequest
    {
        public DeviceInfoHeader Header;
        public uint Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSource
    {
        public DisplayEndpoint Endpoint;
        public uint ModeInfoIndex;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public DisplayEndpoint Endpoint;
        public uint ModeInfoIndex;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshRateNumerator;
        public uint RefreshRateDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DisplayPath
    {
        public PathSource Source;
        public PathTarget Target;
        public uint Flags;
    }

    // QueryDisplayConfig requires the 64-byte DISPLAYCONFIG_MODE_INFO buffer even though we only read paths.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct ModeInfo;

    [LibraryImport("user32.dll")]
    private static partial int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [LibraryImport("user32.dll")]
    private static partial int QueryDisplayConfig(
        uint flags, ref uint pathCount, DisplayPath* paths, ref uint modeCount, ModeInfo* modes, nint topologyId);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigGetDeviceInfo(DeviceInfoHeader* request);

    [LibraryImport("user32.dll")]
    private static partial int DisplayConfigSetDeviceInfo(DeviceInfoHeader* request);
}
