using System.Runtime.InteropServices;
using BrowsePocket.Browser;

namespace BrowsePocket.App;

/// <summary>What Windows says about the PC's power, for saving it on battery (Settings › Performance).</summary>
internal static class PowerStatus
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    private static (byte AcLine, byte EnergySaver) Read()
    {
#if DEBUG
        // Debug builds can pretend to be on battery (BP_FAKE_BATTERY=1), to test power saving on a plugged-in PC.
        if (System.Environment.GetEnvironmentVariable("BP_FAKE_BATTERY") == "1") return (0, 0);
#endif
        return GetSystemPowerStatus(out var status) ? (status.AcLineStatus, status.SystemStatusFlag) : ((byte)255, (byte)0);
    }

    public static bool OnBattery => Read().AcLine == 0;

    public static bool EnergySaverOn => Read().EnergySaver == 1;

    /// <summary>True while power should be saved: the person's choice, and what Windows reports now.</summary>
    public static bool Saving
    {
        get
        {
            var (acLine, energySaver) = Read();
            return TabLifecycle.ShouldSavePower(Engine.Settings.SavePowerOnBattery, acLine, energySaver);
        }
    }
}
