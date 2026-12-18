using AsusMon.Ddc;

namespace AsusMon.Monitors;

/// <summary>A continuous VCP feature reading, e.g. brightness 0-100.</summary>
internal readonly record struct Reading(uint Current, uint Maximum)
{
    public override string ToString() => $"{Current} / {Maximum}";
}

/// <summary>
/// The Display Color Space half of a packed 0xDC reading. <paramref name="Option"/>
/// is null when the panel reports a space this build has no name for.
/// </summary>
internal sealed record ColorSpaceState(EnumOption? Option, uint Value, uint Maximum)
{
    public string Describe() => Option?.Name ?? $"unrecognized (0x{Value:X2})";
}

/// <summary>Everything the CLI and the GUI display about one monitor.</summary>
internal sealed class DisplaySummary
{
    public required int Index { get; init; }

    public required string Description { get; init; }

    public required string DeviceName { get; init; }

    public required bool IsPrimary { get; init; }

    public string? Model { get; init; }

    public string? MccsVersion { get; init; }

    public ProductLine ProductLine { get; init; }

    /// <summary>Raw value of 0xEF, the vendor probe DisplayWidgetCenter uses.</summary>
    public uint? VendorCode { get; init; }

    public bool IsAsus { get; init; }

    public bool IsHdrActive { get; init; }

    public GameVisualMode? CurrentMode { get; init; }

    /// <summary>Raw current value of the feature that carries the preset.</summary>
    public uint? CurrentModeValue { get; init; }

    /// <summary>Display Color Space, null on panels that do not offer one.</summary>
    public ColorSpaceState? ColorSpace { get; init; }

    public IReadOnlyList<GameVisualMode> AvailableModes { get; init; } = [];

    public Reading? Brightness { get; init; }

    public Reading? Contrast { get; init; }

    public Reading? Sharpness { get; init; }

    public Reading? Volume { get; init; }

    public uint? InputSource { get; init; }

    public string? InputSourceName => InputSource is { } source ? InputSourceNames.Describe(source) : null;

    public string? Capabilities { get; init; }
}

/// <summary>
/// Reads and writes ASUS monitor state over DDC/CI.
/// </summary>
internal sealed class AsusDisplay : IDisposable
{
    private DdcMonitor _monitor;
    private readonly CapabilityCache? _cache;
    private MonitorCapabilities? _capabilities;
    private bool _capabilitiesLoaded;
    private uint? _vendorCode;
    private bool _vendorCodeLoaded;
    private bool _hdrActive;
    private bool _hdrLoaded;

    public AsusDisplay(DdcMonitor monitor, int index, CapabilityCache? cache = null)
    {
        _monitor = monitor;
        Index = index;
        _cache = cache;
    }

    public int Index { get; }

    public string Description => _monitor.Description;

    public string DeviceName => _monitor.DeviceName;

    public bool IsPrimary => _monitor.IsPrimary;

    /// <summary>True when the capability string came from the on-disk cache.</summary>
    public bool CapabilitiesFromCache { get; private set; }

    /// <summary>
    /// The capability string, resolved once per process.
    /// </summary>
    /// <remarks>
    /// Reading this from the panel costs several seconds, so the on-disk cache
    /// is consulted first. The string is fixed in firmware, so a stale entry is
    /// only possible after a monitor firmware update — <c>--refresh</c> exists
    /// for that case.
    /// </remarks>
    public MonitorCapabilities? Capabilities
    {
        get
        {
            if (_capabilitiesLoaded)
            {
                return _capabilities;
            }

            _capabilitiesLoaded = true;

            string hardwareId = _monitor.HardwareId;

            if (_cache is { } cache && cache.TryGet(hardwareId, out string? cached))
            {
                CapabilitiesFromCache = true;
                MonitorCapabilities.TryParse(cached, out _capabilities);
                return _capabilities;
            }

            string? raw = _monitor.TryGetCapabilities();
            MonitorCapabilities.TryParse(raw, out _capabilities);
            _cache?.Store(hardwareId, Description, raw);

            return _capabilities;
        }
    }

    public string? Model => Capabilities?.Model ?? GuessModelFromDescription();

    public ProductLine ProductLine => ProductLineResolver.FromModel(Model);

    /// <summary>
    /// Vendor probe, cached. DisplayWidgetCenter reads 0xEF and matches the
    /// value against a whitelist of ASUS ranges before unlocking its feature
    /// pages; a non-ASUS panel answers 0 or fails the read outright.
    /// </summary>
    public uint? ReadVendorCode()
    {
        if (!_vendorCodeLoaded)
        {
            _vendorCodeLoaded = true;
            _vendorCode = _monitor.TryGetVcp(Vcp.VendorId, out VcpReading reading) ? reading.Current : null;
        }

        return _vendorCode;
    }

    /// <summary>
    /// True when the panel identifies itself as an ASUS display that speaks the
    /// vendor VCP dialect. GameVisual is only meaningful on these.
    /// </summary>
    public bool IsAsus => ReadVendorCode() is { } code && IsAsusVendorCode(code);

    public static bool IsAsusVendorCode(uint code) => code switch
    {
        0 => false,
        26 => true,
        >= 85 and <= 88 => true,
        >= 102 and <= 105 => true,
        >= 119 and <= 122 => true,
        >= 136 and <= 139 => true,
        >= 153 and <= 156 => true,
        >= 160 and <= 163 => true,
        >= 177 and <= 180 => true,
        >= 194 and <= 197 => true,
        >= 211 and <= 214 => true,
        >= 228 and <= 231 => true,
        >= 245 and <= 248 => true,
        _ => false,
    };

    public Reading? Read(byte code) =>
        _monitor.TryGetVcp(code, out VcpReading reading)
            ? new Reading(reading.Current, reading.Maximum)
            : null;

    public bool Write(byte code, uint value) => _monitor.TrySetVcp(code, value);

    /// <summary>
    /// GameVisual presets this panel actually offers. Empty for anything that
    /// is not an ASUS display, since 0xDC and 0xE2 are vendor-defined and mean
    /// something else — or nothing — elsewhere.
    /// </summary>
    public IReadOnlyList<GameVisualMode> AvailableModes =>
        IsAsus ? GameVisualCatalog.ForMonitor(ProductLine, Capabilities) : [];

    /// <summary>
    /// True when the panel reports an active HDR pipeline, in which case
    /// presets are carried by 0xE2 rather than 0xDC. 0xFE is the sentinel
    /// DisplayWidgetCenter treats as "no HDR support".
    /// </summary>
    public bool IsHdrActive
    {
        get
        {
            if (!_hdrLoaded)
            {
                _hdrLoaded = true;
                _hdrActive = IsAsus && IsPanelHdrActive(Read(Vcp.HdrMode));
            }

            return _hdrActive;
        }
    }

    private static bool IsPanelHdrActive(Reading? reading) => reading is { Current: > 0 and not 0xFE };

    /// <summary>Resolves the preset currently selected on the monitor.</summary>
    public (GameVisualMode? Mode, uint? RawValue) ReadCurrentMode()
    {
        IReadOnlyList<GameVisualMode> modes = AvailableModes;

        if (!IsAsus)
        {
            return (null, null);
        }

        byte code = IsHdrActive
            ? Vcp.HdrMode
            : ProductLine == ProductLine.ProArt ? Vcp.GameVisualProArt : Vcp.GameVisual;

        if (Read(code) is not { } reading)
        {
            return (null, null);
        }

        // On 0xDC the high byte is the Display Color Space, not part of the
        // preset, so a panel set to sRGB reads 0x0104 for preset 4. ASUS masks
        // the same way in VCPAPI.GetSplendidModeFromTable. 0xE2 and 0xE3 are
        // left alone: there the high byte really does select the preset family.
        uint lookup = code == Vcp.GameVisual ? ColorSpace.PresetOf(reading.Current) : reading.Current;

        GameVisualMode? match = modes.FirstOrDefault(
            m => m.Code == code && m.Value == lookup);

        return (match, reading.Current);
    }

    /// <summary>
    /// Reads the Display Color Space out of the high byte of 0xDC. The panel
    /// reports its range there too (max 0x020A means spaces 0..2), so a high
    /// max byte of zero means this model has no such setting.
    /// </summary>
    public ColorSpaceState? ReadColorSpace()
    {
        if (!IsAsus || ProductLine == ProductLine.ProArt)
        {
            return null;
        }

        if (Read(Vcp.GameVisual) is not { } reading)
        {
            return null;
        }

        uint maximum = ColorSpace.SpaceOf(reading.Maximum);

        if (maximum == 0)
        {
            return null;
        }

        uint value = ColorSpace.SpaceOf(reading.Current);

        return new ColorSpaceState(ColorSpace.Describe(value), value, maximum);
    }

    /// <summary>
    /// Writes the Display Color Space while leaving the preset in the low byte
    /// untouched.
    /// </summary>
    public bool ApplyColorSpace(uint space, out uint readBack)
    {
        if (Read(Vcp.GameVisual) is not { } current)
        {
            readBack = uint.MaxValue;
            return false;
        }

        uint value = ColorSpace.Pack(space, current.Current);

        if (!Write(Vcp.GameVisual, value))
        {
            readBack = uint.MaxValue;
            return false;
        }

        Thread.Sleep(150);

        readBack = Read(Vcp.GameVisual)?.Current ?? uint.MaxValue;
        return readBack == value;
    }

    /// <summary>
    /// Switches Windows to the preset's pipeline, then writes and verifies the preset over DDC/CI.
    /// Returns an error message on failure.
    /// </summary>
    public string? ApplyMode(GameVisualMode mode)
    {
        bool hdr = mode.Family != GameVisualFamily.Sdr;
        _hdrLoaded = false;

        if (WindowsHdr.EnsureState(DeviceName, hdr, out bool changed) is { } hdrError)
        {
            return hdrError;
        }

        string? presetError = ApplyPanelMode(mode, hdr, changed);
        return changed && presetError is not null
            ? $"Windows HDR is now {(hdr ? "on" : "off")}, but the preset was not confirmed. {presetError}"
            : presetError;
    }

    private string? ApplyPanelMode(GameVisualMode mode, bool hdr, bool pipelineChanged)
    {
        uint value = mode.Value;

        // DisplayWidgetCenter remaps sRGB to the calibrated preset when the
        // panel ships an sRGB Cal mode instead of plain sRGB.
        if (mode is { Family: GameVisualFamily.Sdr, Value: 0x03 } &&
            ProductLine == ProductLine.Gaming &&
            Capabilities is { } caps &&
            caps.ValuesFor(Vcp.GameVisual) is { Count: > 0 } declared &&
            !declared.Contains(0x03u) &&
            declared.Contains(0x0Au))
        {
            value = 0x0A;
        }

        if (!pipelineChanged)
        {
            return WritePreset(mode.Code, value, mode.Code == Vcp.GameVisual ? Read(Vcp.GameVisual) : null);
        }

        string error = $"The monitor did not become ready for {(hdr ? "HDR" : "SDR")}.";
        long start = Environment.TickCount64;

        do
        {
            // A pipeline switch can reset the link even after the panel begins to answer DDC/CI requests.
            if (ReopenMonitor() && Read(mode.Code) is { Current: not 0xFE } preset &&
                (hdr ? IsPanelHdrActive(preset) : PanelIsReadyForSdr()))
            {
                if (WritePreset(mode.Code, value, preset) is not { } writeError)
                {
                    return null;
                }

                error = writeError;
            }

            Thread.Sleep(100);
        }
        while (Environment.TickCount64 - start < 5000);

        return error;
    }

    private bool PanelIsReadyForSdr() => Read(Vcp.HdrMode) switch
    {
        { Current: 0 or 0xFE } => true,
        null => Capabilities?.Supports(Vcp.HdrMode) != true,
        _ => false,
    };

    private string? WritePreset(byte code, uint value, Reading? current)
    {
        // 0xDC packs the Display Color Space into its high byte. Writing a bare
        // preset number - which is what DisplayWidgetCenter does - zeroes that
        // byte and silently drags the panel back to Wide Gamut, so carry the
        // current space across.
        if (code == Vcp.GameVisual)
        {
            if (current is not { } packed)
            {
                return "Could not read the current Display Color Space from VCP 0xDC.";
            }

            value = ColorSpace.Pack(ColorSpace.SpaceOf(packed.Current), value);
        }

        if (!Write(code, value))
        {
            return $"Could not write preset 0x{value:X4} to VCP 0x{code:X2}.";
        }

        Thread.Sleep(150);

        return Read(code)?.Current switch
        {
            null => $"The monitor did not acknowledge VCP 0x{code:X2}.",
            uint readBack when readBack == value => null,
            uint readBack => $"Wrote preset 0x{value:X4} to VCP 0x{code:X2}, but the monitor reports 0x{readBack:X4}.",
        };
    }

    private bool ReopenMonitor()
    {
        List<DdcMonitor> monitors = MonitorEnumerator.Enumerate(DeviceName);

        if (monitors is [DdcMonitor replacement] &&
            string.Equals(replacement.HardwareId, _monitor.HardwareId, StringComparison.OrdinalIgnoreCase))
        {
            _monitor.Dispose();
            _monitor = replacement;
            return true;
        }

        foreach (DdcMonitor monitor in monitors)
        {
            monitor.Dispose();
        }

        return false;
    }

    /// <summary>
    /// Writes a continuous feature (brightness, contrast, ...) and reads it
    /// back. Panels settle faster on these than on preset switches, but the
    /// read-back is still the only confirmation DDC/CI offers.
    /// </summary>
    public bool ApplyLevel(byte code, uint value, out uint readBack)
    {
        if (!Write(code, value))
        {
            readBack = uint.MaxValue;
            return false;
        }

        Thread.Sleep(60);

        readBack = Read(code)?.Current ?? uint.MaxValue;
        return readBack == value;
    }

    public DisplaySummary Summarize(bool includeCapabilities = false)
    {
        uint? vendor = ReadVendorCode();
        (GameVisualMode? mode, uint? raw) = ReadCurrentMode();

        return new DisplaySummary
        {
            Index = Index,
            Description = Description,
            DeviceName = DeviceName,
            IsPrimary = IsPrimary,
            Model = Model,
            MccsVersion = Capabilities?.MccsVersion,
            ProductLine = ProductLine,
            VendorCode = vendor,
            IsAsus = IsAsus,
            IsHdrActive = IsHdrActive,
            CurrentMode = mode,
            CurrentModeValue = raw,
            ColorSpace = ReadColorSpace(),
            AvailableModes = AvailableModes,
            Brightness = Read(Vcp.Brightness),
            Contrast = Read(Vcp.Contrast),
            Sharpness = Read(Vcp.Sharpness),
            Volume = Read(Vcp.AudioVolume),
            InputSource = Read(Vcp.InputSource)?.Current,
            Capabilities = includeCapabilities ? Capabilities?.Raw : null,
        };
    }

    /// <summary>
    /// Last resort when the panel refuses a capability request: derive a model
    /// token from the driver description, e.g. "ROG SWIFT PG32UCWM".
    /// </summary>
    private string? GuessModelFromDescription()
    {
        foreach (string part in Description.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length >= 4 &&
                char.IsLetter(part[0]) &&
                char.IsLetter(part[1]) &&
                part.Any(char.IsDigit))
            {
                return part;
            }
        }

        return null;
    }

    public void Dispose() => _monitor.Dispose();
}

/// <summary>MCCS input source names (feature 0x60).</summary>
internal static class InputSourceNames
{
    public static string Describe(uint value) => value switch
    {
        0x01 => "Analog 1",
        0x02 => "Analog 2",
        0x03 => "DVI 1",
        0x04 => "DVI 2",
        0x05 => "Composite 1",
        0x06 => "Composite 2",
        0x07 => "S-Video 1",
        0x08 => "S-Video 2",
        0x09 => "Tuner 1",
        0x0A => "Tuner 2",
        0x0B => "Tuner 3",
        0x0C => "Component 1",
        0x0D => "Component 2",
        0x0E => "Component 3",
        0x0F => "DisplayPort 1",
        0x10 => "DisplayPort 2",
        0x11 => "HDMI 1",
        0x12 => "HDMI 2",
        0x13 => "HDMI 3",
        0x14 => "HDMI 4",
        0x15 => "Thunderbolt 1",
        0x16 => "Thunderbolt 2",
        0x17 => "Thunderbolt 3",
        0x18 => "Thunderbolt 4",
        0x1A => "USB Type-C 1",
        0x1B => "USB Type-C 2",
        0x1C => "USB Type-C 3",
        0x1D => "USB Type-C 4",
        _ => $"0x{value:X2}",
    };
}

/// <summary>Opens every DDC/CI-capable monitor attached to the system.</summary>
internal static class DisplayCatalog
{
    public static List<AsusDisplay> Open(CapabilityCache? cache = null)
    {
        List<AsusDisplay> displays = [];
        int index = 0;

        foreach (DdcMonitor monitor in MonitorEnumerator.Enumerate())
        {
            displays.Add(new AsusDisplay(monitor, index++, cache));
        }

        return displays;
    }
}
