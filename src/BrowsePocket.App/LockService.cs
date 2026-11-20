using System.Runtime.InteropServices;
using BrowsePocket.Data;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using Windows.Security.Credentials.UI;

namespace BrowsePocket.App;

/// <summary>
/// The app lock (FR-37): while it is on, every window, private ones too, shows a lock screen until
/// the PIN, or Windows Hello when the user chose it, is given. It locks when the app starts, when
/// Windows locks, and when the user asks. The PIN is a salted PBKDF2 hash in <c>lock.json</c>, with
/// a growing wait after repeated misses; neither it nor the setting is part of a backup.
/// </summary>
public static class LockService
{
    private static readonly JsonStore<PinLockFile> Store = new(Path.Combine(Engine.DataDirectory, "lock.json"));
    private static readonly Lock Gate = new();
    private static PinLockFile? _file;
    private static DispatcherQueue? _queue;

    private static PinLockFile File => _file ??= Store.Load();

    /// <summary>True while the lock screens are up.</summary>
    public static bool Locked { get; private set; }

    /// <summary>Raised on the UI thread when the app locks or unlocks.</summary>
    public static event Action? Changed;

    public static bool HasPin
    {
        get
        {
            lock (Gate) return File.IsSet;
        }
    }

    /// <summary>True when the lock is on and a PIN exists.</summary>
    public static bool Enabled => Engine.Settings.AppLock && HasPin;

    /// <summary>Call once at start, on the UI thread: locks if the lock is on, and watches for Windows locking.</summary>
    public static void Start()
    {
        _queue = DispatcherQueue.GetForCurrentThread();
        Locked = Enabled;
        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock && Engine.Settings.LockOnWindowsLock) _queue.TryEnqueue(Lock);
        };
    }

    public static void Lock()
    {
        if (!Enabled || Locked) return;
        Locked = true;
        Changed?.Invoke();
    }

    public static void Unlock()
    {
        if (!Locked) return;
        Locked = false;
        Changed?.Invoke();
    }

    /// <summary>Checks a PIN off the UI thread (the hash is deliberately slow) and saves the failure count.</summary>
    public static Task<PinCheck> VerifyPinAsync(string pin) => Task.Run(() =>
    {
        lock (Gate)
        {
            var result = PinLock.Verify(File, pin, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            Save();
            return result;
        }
    });

    /// <summary>Sets a new PIN, which also clears any wait from earlier misses.</summary>
    public static Task SetPinAsync(string pin) => Task.Run(() =>
    {
        var created = PinLock.Create(pin);
        lock (Gate)
        {
            _file = created;
            Save();
        }
    });

    /// <summary>Forgets the PIN, for when the lock is turned off.</summary>
    public static void ClearPin()
    {
        lock (Gate)
        {
            _file = new PinLockFile();
            try
            {
                if (System.IO.File.Exists(Path.Combine(Engine.DataDirectory, "lock.json"))) System.IO.File.Delete(Path.Combine(Engine.DataDirectory, "lock.json"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Engine.Log($"Lock file not removed: {e.Message}");
            }
        }
    }

    private static void Save()
    {
        try
        {
            Store.Save(File);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Engine.Log($"Lock file not saved: {e.Message}");
        }
    }

    // ---- Windows Hello -----------------------------------------------------------------------------

    [ComImport, Guid("39E050C3-4E74-441A-8DC0-B81104DF949C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUserConsentVerifierInterop
    {
        // IInspectable's three methods, which this interface inherits.
        void GetIids(out int count, out IntPtr iids);
        void GetRuntimeClassName(out IntPtr name);
        void GetTrustLevel(out int level);
        IntPtr RequestVerificationForWindowAsync(IntPtr appWindow, IntPtr message, ref Guid riid);
    }

    private static readonly Guid AsyncOperationId = new("FD596FFD-2318-558F-9DBE-D21DF43764A5"); // IAsyncOperation<UserConsentVerificationResult>

    /// <summary>True when Windows Hello (or the Windows PIN) is set up on this PC.</summary>
    public static async Task<bool> HelloAvailableAsync()
    {
        try
        {
            return await UserConsentVerifier.CheckAvailabilityAsync() == UserConsentVerifierAvailability.Available;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException)
        {
            return false;
        }
    }

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr hstring);

    /// <summary>Asks Windows to verify the user, with the prompt over <paramref name="window"/>.</summary>
    public static async Task<bool> VerifyWithHelloAsync(Microsoft.UI.Xaml.Window window, string message)
    {
        var text = IntPtr.Zero;
        try
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
            var interop = UserConsentVerifier.As<IUserConsentVerifierInterop>();
            Marshal.ThrowExceptionForHR(WindowsCreateString(message, message.Length, out text));
            var id = AsyncOperationId;
            var operation = WinRT.MarshalInterface<Windows.Foundation.IAsyncOperation<UserConsentVerificationResult>>.FromAbi(
                interop.RequestVerificationForWindowAsync(handle, text, ref id));
            var result = await operation;
            Engine.Log($"Windows Hello result: {result}");
            return result == UserConsentVerificationResult.Verified;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or InvalidOperationException)
        {
            Engine.Log($"Windows Hello failed: {e.Message}");
            return false;
        }
        finally
        {
            if (text != IntPtr.Zero) WindowsDeleteString(text);
        }
    }
}
