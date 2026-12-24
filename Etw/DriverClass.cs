namespace ThreadScope;

internal static class DriverClass
{
    private static readonly (string Class, string[] Names)[] Table =
    {
        ("GPU", new[] { "nvlddmkm", "nvpcf", "dxgkrnl", "dxgmms1", "dxgmms2", "amdkmdag", "atikmdag", "amdkmpfd", "igdkmd64", "igdkmdn64", "nvvad", "nvhda" }),
        ("Network", new[] { "ndis", "tcpip", "netio", "nwifi", "vwifibus", "rt640x64", "rt68cx21x64", "rtwlane", "e1d65x64", "e2f", "igc", "netwtw", "afd", "http", "wfplwfs", "nsiproxy", "mrvlpcie", "bcmwl", "qcwlan", "mtkwl", "wdiwifi", "ndiswan" }),
        ("Audio", new[] { "portcls", "hdaudbus", "usbaudio", "usbaudio2", "ks", "ksthunk", "rtkvhd64", "hdaudio", "wdmaud", "drmk", "intcaudiobus", "cmudaxp", "ccaudio" }),
        ("USB/HID", new[] { "usbxhci", "usbport", "usbhub", "usbhub3", "ucx01000", "usbccgp", "hidusb", "hidclass", "hidparse", "kbdclass", "mouclass", "kbdhid", "mouhid", "i8042prt", "bthport", "bthusb", "hidbth", "xusb22", "xinputhid" }),
        ("Storage", new[] { "stornvme", "storport", "nvme", "storahci", "disk", "partmgr", "volmgr", "volsnap", "ntfs", "fltmgr", "wdfilter", "mpfilter", "refs", "classpnp", "scsiport", "iaStorAC", "iastorav", "amdsbs", "amdnvme" }),
        ("System", new[] { "ntoskrnl", "ntkrnlmp", "hal", "acpi", "intelppm", "amdppm", "wdf01000", "pci", "msisadrv", "pcw", "clipsp", "cng", "ksecdd", "wmilib", "wmixwdm", "amdpsp", "amdgpio2", "amdgpio3", "amdfendr", "amdpmf", "amdsmbus", "amd_ppm" }),
    };

    public static string Of(string module)
    {
        if (module.Length == 0) return "Unknown";
        string m = module.ToLowerInvariant();
        if (m.EndsWith(".sys") || m.EndsWith(".exe") || m.EndsWith(".dll")) m = m.Substring(0, m.Length - 4);
        foreach (var (cls, names) in Table)
            foreach (var n in names)
                if (m == n || m.StartsWith(n)) return cls;
        return "Other";
    }
}
