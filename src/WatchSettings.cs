using System;
using System.IO;
using System.Reflection;
using System.Security;
using System.Threading;
using Microsoft.Win32;

namespace DriverScope
{
    internal static class WatchSettings
    {
        const string Settings = @"Software\driv";
        const string Interval = "WatchHours";
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Entry = "drivWatch";
        const string Argument = " --watch";

        static bool Valid(int hours)
        {
            return hours == 1 || hours == 6 || hours == 12 || hours == 24;
        }

        static string Command(string executable)
        {
            return "\"" + executable + "\"" + Argument;
        }

        static bool Owns(string value, string executable)
        {
            return !String.IsNullOrEmpty(executable) && value != null
                && value.EndsWith(Argument, StringComparison.Ordinal)
                && String.Equals(value, Command(executable), StringComparison.OrdinalIgnoreCase);
        }

        // Missing and malformed entries are different: only a missing slot is free.
        static string Registration(RegistryKey run)
        {
            if (run == null || !Array.Exists(run.GetValueNames(),
                name => String.Equals(name, Entry, StringComparison.OrdinalIgnoreCase))) return null;
            if (run.GetValueKind(Entry) != RegistryValueKind.String) return String.Empty;
            return run.GetValue(Entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? String.Empty;
        }

        internal static int EffectiveHours(object hours, object command, string executable)
        {
            return hours is int && Valid((int)hours) && Owns(command as string, executable) ? (int)hours : 0;
        }

        internal static int Hours
        {
            get
            {
                try
                {
                    using (var settings = Registry.CurrentUser.OpenSubKey(Settings))
                    {
                        if (settings == null) return 0;
                        var hours = settings.GetValue(Interval, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                        if (!(hours is int) || !Valid((int)hours)) return 0;
                        using (var run = Registry.CurrentUser.OpenSubKey(Run))
                            return EffectiveHours(hours, Registration(run), Assembly.GetExecutingAssembly().Location);
                    }
                }
                catch (UnauthorizedAccessException) { return 0; }
                catch (SecurityException) { return 0; }
                catch (IOException) { return 0; }
            }
        }

        internal static bool LaunchAllowed { get { return Hours != 0; } }

        internal static void SetHours(int hours)
        {
            if (hours != 0 && !Valid(hours)) throw new ArgumentOutOfRangeException("hours");
            // Serialize changes from the installed and portable copies in this session.
            using (var gate = new Mutex(false, @"Local\driv-WatchSettings"))
            {
                try
                {
                    if (!gate.WaitOne(0)) throw new InvalidOperationException("Параметры проверки уже меняются в другом окне.");
                }
                catch (AbandonedMutexException) { } // Ownership transferred to this thread.
                try { Save(hours, Assembly.GetExecutingAssembly().Location); }
                finally { gate.ReleaseMutex(); }
            }
        }

        static void Save(int hours, string executable)
        {
            if (hours == 0)
            {
                using (var run = Registry.CurrentUser.OpenSubKey(Run, true))
                {
                    if (!Owns(Registration(run), executable)) return;
                    run.DeleteValue(Entry);
                }
                using (var settings = Registry.CurrentUser.OpenSubKey(Settings, true))
                    if (settings != null) settings.DeleteValue(Interval, false);
                return;
            }

            var command = Command(executable);
            if (String.IsNullOrEmpty(executable) || !Path.IsPathRooted(executable) || command.Length > 260)
                throw new InvalidOperationException("Для автозапуска нужен полный путь к driv. Переместите программу в папку с более коротким путём.");
            using (var run = Registry.CurrentUser.CreateSubKey(Run))
            {
                if (run == null) throw new UnauthorizedAccessException("Недоступны параметры автозапуска Windows.");
                var existing = Registration(run);
                if (existing != null && !Owns(existing, executable))
                    throw new InvalidOperationException("Запись автозапуска drivWatch занята. Отключите фоновую проверку в другой копии driv.");
                using (var settings = Registry.CurrentUser.CreateSubKey(Settings))
                {
                    if (settings == null) throw new UnauthorizedAccessException("Не удалось открыть настройки driv.");
                    // Set the interval first. On failure no new Run command is left behind.
                    var previous = settings.GetValue(Interval, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    settings.SetValue(Interval, hours, RegistryValueKind.DWord);
                    if (existing != null) return;
                    try { run.SetValue(Entry, command, RegistryValueKind.String); }
                    catch
                    {
                        if (previous is int) settings.SetValue(Interval, previous, RegistryValueKind.DWord);
                        else settings.DeleteValue(Interval, false);
                        throw;
                    }
                }
            }
        }
    }
}
