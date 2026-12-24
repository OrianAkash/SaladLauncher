using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GameLauncher.Services;

/// <summary>
/// No Windows notifications in console mode, and the user's own setting back afterwards, whatever happens.
///
/// Windows has no official way for an app to do this (its focus sessions need a key from Microsoft). This uses what the
/// Settings app itself uses, the quiet hours settings of the notification service. It isn't documented, but the same since
/// Windows 10 (2018). It is only used when it answers as expected: if an update of Windows changes it, notifications simply
/// stay as they are, with Windows' own rule for full screen apps still in place.
///
/// Windows knows three levels: off, priority only (what "Do not disturb" switches on) and alarms only. Console mode sets
/// alarms only: with priority only, calls, reminders and the apps on the priority list still show. Missed ones wait in the
/// notification center.
///
/// What to go back to is written down before anything is changed, and put back by whoever comes first:
/// - leaving console mode, or closing the launcher
/// - the guard (--quiet-guard), which waits for the launcher to go: a crash, Task Manager, or Windows shutting down
/// - a line in Windows' own list of things to run once at the next sign in (--quiet-restore): the power went out
/// - the launcher itself, the next time it starts, or its uninstaller.
/// A level the user picks meanwhile is theirs and stays.
/// </summary>
internal static partial class DoNotDisturb
{
    private const string Prefix = "Microsoft.QuietHoursProfile.";
    private const string Off = Prefix + "Unrestricted", Priority = Prefix + "PriorityOnly", Alarms = Prefix + "AlarmsOnly";

    public const string GuardArgument = "--quiet-guard", RestoreArgument = "--quiet-restore";

    /// <summary>Tests: a file stands in for Windows' setting, so trying things out never touches the real one.</summary>
    private static readonly bool DryRun = Environment.GetEnvironmentVariable("GAMELAUNCHER_QUIET_DRYRUN") == "1";

    private static string SessionFile => Path.Combine(App.DataDir, "notifications.txt");

    /// <param name="Owner">The launcher that is in console mode (its process id).</param>
    /// <param name="Before">The user's own level, to go back to.</param>
    private sealed record Session(int Owner, string Before);

    // ---------- For the launcher ----------

    private static readonly Lock Gate = new();
    private static Task _last = Task.CompletedTask;

    /// <summary>One after the other in the background: Windows answers in a few ms, but nothing on screen waits for it.</summary>
    private static Task InTurn(Action action)
    {
        lock (Gate)
            return _last = _last.ContinueWith(_ =>
            {
                try { action(); }
                catch (Exception e) { App.Note($"notifications: {e.GetType().Name}: {e.Message}"); }
            }, TaskScheduler.Default);
    }

    /// <summary>Console mode opened.</summary>
    public static void Begin() => InTurn(() => Exclusive(Quiet));

    /// <summary>Console mode closed.</summary>
    public static Task End() => InTurn(() => Exclusive(() =>
    {
        if (Load()?.Owner == Environment.ProcessId) PutBack();
    }));

    /// <summary>At the launcher's start: what a launcher before this one could not put back.</summary>
    public static void Recover() => InTurn(() => Exclusive(() =>
    {
        if (Load() is { } session && !Running(session.Owner)) PutBack();
    }));

    /// <summary>A game came up. Windows has rules of its own for games and full screen apps, which can bring another
    /// level: looked at again a little later, when they have settled.</summary>
    public static async void CheckSoon()
    {
        foreach (var seconds in (int[])[3, 12])
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
            _ = InTurn(() => Exclusive(() =>
            {
                if (Load()?.Owner != Environment.ProcessId || Read(Slot.User) != Alarms) return; // the user picked another one
                var active = Read(Slot.Active);
                if (active is null or Alarms) return;
                Set(Alarms);
                App.Note($"notifications: Windows went to {Name(active)}, now {Name(Read(Slot.Active) ?? "unknown")}");
            }));
        }
    }

    private static void Quiet()
    {
        var left = Load(); // from a launcher that never got to it: what it wrote down is still the user's own level
        if (left is not null && left.Owner != Environment.ProcessId && Running(left.Owner)) return; // another one is at it
        var now = Read(Slot.User);
        if (Read(Slot.Off) != Off || now is not (Off or Priority or Alarms))
        {
            App.Note("notifications: Windows doesn't answer as expected, left as they are");
            return;
        }
        var before = left is not null && now == Alarms ? left.Before : now;
        if (before == Alarms) return; // as quiet as it gets, by the user's own choice
        Save(new Session(Environment.ProcessId, before));
        if (!File.Exists(SessionFile)) return; // nothing to go back by: then nothing is changed
        NextSignIn(true);
        StartGuard();
        App.Note($"notifications: {(Set(Alarms) ? "off" : "could not be switched off")}, before: {Name(before)}");
    }

    /// <summary>Back to the user's own level. False when Windows didn't take it.</summary>
    /// <param name="keep">Windows is shutting down: looked at once more at the next sign in, in case this came too late.</param>
    private static bool PutBack(bool keep = false)
    {
        if (Load() is not { } session) return true;
        var now = Read(Slot.User);
        if (now is null) return false;
        if (now == Alarms)
        {
            if (!Set(session.Before)) return false;
            App.Note($"notifications: back to {Name(session.Before)}", wait: true);
        }
        else App.Note($"notifications: {Name(now)} by now, left as they are", wait: true);
        if (keep) return true;
        NextSignIn(false);
        try { File.Delete(SessionFile); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return true;
    }

    // ---------- The helpers (no window, no admin rights) ----------

    private static void StartGuard()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{GuardArgument} {Environment.ProcessId}") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { App.Note($"notifications: guard did not start: {e.Message}"); }
    }

    /// <summary>SaladLauncher.exe --quiet-guard &lt;the launcher's process id&gt;. Leaves with console mode, or puts everything
    /// back once the launcher is gone.</summary>
    public static int RunGuard(int launcher)
    {
        var tries = 0;
        HelperLoop.Run(1000, () =>
        {
            if (Load() is not { } session || session.Owner != launcher) return false; // over, or another launcher has it
            if (Running(launcher)) return true;
            var done = false;
            Exclusive(() => done = Load()?.Owner != launcher || PutBack());
            return !done && ++tries < 60;
        },
        shuttingDown: () => Exclusive(() => PutBack(keep: true)));
        return 0;
    }

    /// <summary>SaladLauncher.exe --quiet-restore [folder], once at the next sign in. Nothing to do if all went well.</summary>
    public static int RunRestore()
    {
        for (var i = 0; i < 20; i++)
        {
            var done = false;
            Exclusive(() => done = Load() is not { } session || (!Running(session.Owner) && PutBack()));
            if (done) break;
            Thread.Sleep(1000); // Windows' notifications may still be starting, or that launcher still ending
        }
        return 0;
    }

    private static bool Running(int launcher) =>
        string.Equals(Native.ProcessPath(launcher), Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);

    private const string OnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce", OnceValue = "Salad Launcher notifications";

    private static void NextSignIn(bool on)
    {
        var folder = Environment.GetEnvironmentVariable("GAMELAUNCHER_DATA") is { Length: > 0 } ? $" \"{App.DataDir}\"" : "";
        var command = $"\"{Environment.ProcessPath}\" {RestoreArgument}{folder}";
        try
        {
            if (DryRun)
            {
                var file = Path.Combine(App.DataDir, "notifications-once.txt");
                if (on) File.WriteAllText(file, command); else File.Delete(file);
                return;
            }
            using var key = Registry.CurrentUser.CreateSubKey(OnceKey, writable: true);
            if (on) key.SetValue(OnceValue, command);
            else key.DeleteValue(OnceValue, throwOnMissingValue: false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    // ---------- What to go back to ----------

    private static void Exclusive(Action action)
    {
        using var gate = new Mutex(false, @"Local\Salad Launcher notifications");
        var mine = false;
        try
        {
            try { mine = gate.WaitOne(5000); }
            catch (AbandonedMutexException) { mine = true; } // the other one ended while it had it
            action();
        }
        finally { if (mine) gate.ReleaseMutex(); }
    }

    private static Session? Load()
    {
        try
        {
            if (!File.Exists(SessionFile)) return null;
            var lines = File.ReadAllLines(SessionFile);
            return lines.Length >= 2 && int.TryParse(lines[0], out var owner) && lines[1] is Off or Priority ? new Session(owner, lines[1]) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void Save(Session session)
    {
        try
        {
            Directory.CreateDirectory(App.DataDir);
            var tmp = SessionFile + ".tmp";
            File.WriteAllLines(tmp, [session.Owner.ToString(), session.Before]);
            File.Move(tmp, SessionFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static string Name(string level) => level switch
    {
        Off => "all shown", Priority => "priority only", Alarms => "alarms only", _ => level,
    };

    // ---------- Windows' quiet hours settings ----------

    private static readonly Guid Class = new("f53321fa-34f8-4b7f-b9a3-361877cb94cf"), Interface = new("6bff4732-81ec-4ffb-ae67-b6c1bc29631f");

    /// <summary>Where the calls sit in IQuietHoursSettings: the user's own level, the one that means everything is shown, and
    /// the one that counts now (Windows' rules included).</summary>
    private enum Slot { User = 3, Off = 9, Active = 12 }

    private const int SetUser = 4;

    private static string FakeFile => Path.Combine(App.DataDir, "notifications-dryrun.txt");

    private static unsafe string? Read(Slot slot)
    {
        if (DryRun)
        {
            if (slot == Slot.Off) return Off;
            return File.Exists(FakeFile) ? File.ReadAllText(FakeFile).Trim() : Off;
        }
        string? level = null;
        WithSettings(settings =>
        {
            char* text = null;
            var result = ((delegate* unmanaged[Stdcall]<nint, char**, int>)(*(void***)settings)[(int)slot])(settings, &text);
            if (result >= 0 && text is not null) level = new string(text);
            if (text is not null) CoTaskMemFree((nint)text);
            return result;
        });
        return level;
    }

    private static unsafe bool Set(string level)
    {
        if (DryRun) { File.WriteAllText(FakeFile, level); return true; }
        var result = WithSettings(settings =>
        {
            fixed (char* text = level)
                return ((delegate* unmanaged[Stdcall]<nint, char*, int>)(*(void***)settings)[SetUser])(settings, text);
        });
        return result >= 0 && Read(Slot.User) == level;
    }

    private delegate int Use(nint settings);

    private static int WithSettings(Use use)
    {
        var started = CoInitializeEx(0, 0 /* multithreaded */);
        try
        {
            var result = CoCreateInstance(Class, 0, 4 /* CLSCTX_LOCAL_SERVER */, Interface, out var settings);
            if (result < 0) return result;
            try { return use(settings); }
            finally { Marshal.Release(settings); }
        }
        finally { if (started >= 0) CoUninitialize(); }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint kind);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid face, out nint made);

    [LibraryImport("ole32.dll")]
    private static partial void CoTaskMemFree(nint memory);
}