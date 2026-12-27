using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;

namespace DriverScope
{
    internal sealed class DriverOffer
    {
        public Guid Id { get; set; }
        public int Revision { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string ClassName { get; set; }
        public string HardwareId { get; set; }
        public string Date { get; set; }
        public string Version { get; set; }
        public string Eula { get; set; }
        public bool Optional { get; set; }
        public long Bytes { get; set; }
    }

    // Keep all WUA objects on the calling worker thread. Only plain metadata crosses into the UI.
    internal static class WindowsUpdates
    {
        private const int Driver = 2, Installation = 1, OptionalInstallation = 4, Succeeded = 2;
        // WUA implicitly filters to DeploymentAction=Installation when this predicate is omitted.
        private const string Criteria = "Type='Driver' AND IsInstalled=0 AND IsHidden=0 AND DeploymentAction=*";

        private static dynamic Create(string component)
        {
            Type type = Type.GetTypeFromProgID("Microsoft.Update." + component, true);
            return Activator.CreateInstance(type);
        }

        private static dynamic StartSession(Func<string, object> create)
        {
            dynamic session = create("Session");
            session.ClientApplicationID = "driv";
            return session;
        }

        private static string Code(int hr)
        {
            return "0x" + hr.ToString("X8", CultureInfo.InvariantCulture);
        }

        private static InvalidOperationException Failure(Exception e)
        {
            string hint;
            switch (unchecked((uint)e.HResult))
            {
                case 0x80070005: hint = "Доступ запрещён. Проверьте права и политики обновления Windows."; break;
                case 0x80070422:
                case 0x8024002E: hint = "Проверьте, разрешена ли работа Центра обновления Windows."; break;
                case 0x80240016: hint = "Дождитесь завершения других обновлений. Возможно, потребуется перезагрузка."; break;
                case 0x80072EE2:
                case 0x80072EE7:
                case 0x8024402C:
                case 0x8024001F: hint = "Проверьте подключение к интернету и повторите попытку."; break;
                default: hint = e.Message; break;
            }
            return new InvalidOperationException("Ошибка Центра обновления Windows (" + Code(e.HResult) + "). " + hint, e);
        }

        private static bool IsCandidate(dynamic update)
        {
            int action = update.DeploymentAction;
            return (int)update.Type == Driver && !(bool)update.IsHidden && !(bool)update.IsInstalled
                && (action == Installation || action == OptionalInstallation);
        }

        private static bool Matches(dynamic update, Guid id, int revision)
        {
            dynamic identity = update.Identity;
            Guid candidate;
            return Guid.TryParse((string)identity.UpdateID, out candidate) && candidate == id &&
                (int)identity.RevisionNumber == revision;
        }

        private static IEnumerable<object> Candidates(dynamic session)
        {
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = true;
            // Retain the system's configured server, including WSUS on managed PCs.
            searcher.IncludePotentiallySupersededUpdates = false;
            dynamic result = searcher.Search(Criteria);
            if ((int)result.ResultCode != Succeeded)
            {
                dynamic warnings = result.Warnings;
                string diagnostic = (int)warnings.Count > 0
                    ? Code((int)warnings[0].HResult)
                    : "WUA " + (int)result.ResultCode;
                throw new InvalidOperationException("Центр обновления Windows не завершил проверку (" + diagnostic + "). Повторите попытку.");
            }
            dynamic updates = result.Updates;
            int count = updates.Count;
            for (int i = 0; i < count; ++i)
            {
                dynamic update = updates[i];
                if (IsCandidate((object)update)) yield return update;
            }
        }

        private static DriverOffer Describe(dynamic update)
        {
            dynamic identity = update.Identity;
            string title = (string)update.Title ?? "";
            // WUA exposes DriverVerDate, but a numeric version is only sometimes present in the title.
            Match version = Regex.Match(title, @"(?:^|\s+-\s+)([0-9]+(?:\.[0-9]+){1,3})\s*$");
            DateTime date = update.DriverVerDate;
            return new DriverOffer
            {
                Id = Guid.Parse((string)identity.UpdateID),
                Revision = identity.RevisionNumber,
                Title = title,
                Description = (string)update.Description ?? "",
                Manufacturer = (string)update.DriverManufacturer ?? "",
                Model = (string)update.DriverModel ?? "",
                ClassName = (string)update.DriverClass ?? "",
                HardwareId = (string)update.DriverHardwareID ?? "",
                Date = date.Year > 1900 ? date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "",
                Version = version.Groups[1].Value,
                Eula = (bool)update.EulaAccepted ? "" : ((string)update.EulaText ?? ""),
                Optional = (int)update.DeploymentAction == OptionalInstallation || (bool)update.BrowseOnly,
                Bytes = Convert.ToInt64((object)update.MaxDownloadSize, CultureInfo.InvariantCulture)
            };
        }

        public static List<DriverOffer> Search(Action<string> status)
        {
            try
            {
                if (status != null) status("Ищем драйверы в Центре обновления Windows…");
                var offers = new List<DriverOffer>();
                foreach (object update in Candidates((object)StartSession(Create)))
                    offers.Add(Describe(update));
                return offers;
            }
            catch (COMException e) { throw Failure(e); }
            catch (UnauthorizedAccessException e) { throw Failure(e); }
        }

        private static void EnsureReady(dynamic installer, Func<string, object> create)
        {
            if ((bool)installer.IsBusy)
                throw new InvalidOperationException("Windows уже устанавливает обновления. Дождитесь окончания и повторите проверку.");
            dynamic system = create("SystemInfo");
            if ((bool)installer.RebootRequiredBeforeInstallation || (bool)system.RebootRequired)
                throw new InvalidOperationException("Сначала перезагрузите компьютер для завершения предыдущих обновлений.");
        }

        private static void CheckResult(string operation, dynamic result, dynamic item)
        {
            int overall = result.ResultCode;
            int individual = item.ResultCode;
            if (overall == Succeeded && individual == Succeeded) return;
            int hr = item.HResult;
            if (hr == 0) hr = result.HResult;
            throw new InvalidOperationException(operation + " не завершена. Код " + Code(hr) +
                " (WUA " + overall + ", пакет " + individual + "). Проверьте журнал Центра обновления Windows.");
        }

        public static bool Install(Guid id, int revision, Action<string> status, Func<DriverOffer, bool> confirm,
                                   Action beforeInstall = null, CancellationToken cancel = default(CancellationToken))
        {
            if (confirm == null) throw new ArgumentNullException("confirm");
            if (status == null) status = delegate { };
            using (var user = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("Для установки требуются права администратора.");
            return InstallOne(id, revision, status, confirm, Create, beforeInstall, cancel);
        }

        // The test suite supplies an in-memory implementation of the WUA components.
        internal static bool InstallOne(Guid id, int revision, Action<string> status,
                                        Func<DriverOffer, bool> confirm, Func<string, object> create, Action beforeInstall = null,
                                        CancellationToken cancel = default(CancellationToken))
        {
            try
            {
                status("Повторно проверяем совместимость драйвера…");
                cancel.ThrowIfCancellationRequested();
                dynamic session = StartSession(create);
                dynamic installer = session.CreateUpdateInstaller();
                EnsureReady((object)installer, create);

                // Never accept a package path, title, URL or a stale COM object from the caller.
                dynamic selected = null;
                foreach (dynamic update in Candidates((object)session))
                {
                    if (Matches((object)update, id, revision))
                    {
                        selected = update;
                        break;
                    }
                }
                if (selected == null)
                    throw new InvalidOperationException("Выбранная версия больше не предлагается Windows. Обновите список драйверов.");
                var offer = Describe((object)selected);
                bool needsEula = !(bool)selected.EulaAccepted;
                if (needsEula && string.IsNullOrWhiteSpace(offer.Eula))
                    throw new InvalidOperationException("Не удалось получить лицензионное соглашение. Установка отменена.");
                if (!confirm(offer)) throw new OperationCanceledException("Установка отменена.");
                EnsureReady((object)installer, create);
                if (!IsCandidate((object)selected) || !Matches((object)selected, id, revision))
                    throw new InvalidOperationException("Состояние пакета изменилось. Повторите поиск обновлений.");
                cancel.ThrowIfCancellationRequested();
                if (needsEula) selected.AcceptEula();

                dynamic batch = create("UpdateColl");
                batch.Add(selected);
                if (!(bool)selected.IsDownloaded)
                {
                    status("Загружаем драйвер через Центр обновления Windows…");
                    dynamic downloader = session.CreateUpdateDownloader();
                    downloader.Updates = batch;
                    cancel.ThrowIfCancellationRequested();
                    dynamic download = downloader.Download();
                    CheckResult("Загрузка", (object)download, (object)download.GetUpdateResult(0));
                    if (!(bool)selected.IsDownloaded)
                        throw new InvalidOperationException("Windows не подтвердила загрузку драйвера.");
                }

                installer.Updates = batch;
                installer.AllowSourcePrompts = false;
                EnsureReady((object)installer, create);
                status("Проверяем устройство перед установкой…");
                if (beforeInstall!=null) beforeInstall();
                // The device check can take time. Recheck WUA after it returns.
                EnsureReady((object)installer, create);
                if (!IsCandidate((object)selected) || !Matches((object)selected, id, revision) || !(bool)selected.IsDownloaded)
                    throw new InvalidOperationException("Состояние пакета изменилось. Повторите поиск обновлений.");
                status("Устанавливаем драйвер. Не выключайте компьютер…");
                cancel.ThrowIfCancellationRequested();
                dynamic result = installer.Install();
                dynamic item = result.GetUpdateResult(0);
                CheckResult("Установка", (object)result, (object)item);
                return (bool)result.RebootRequired || (bool)item.RebootRequired;
            }
            catch (COMException e) { throw Failure(e); }
            catch (UnauthorizedAccessException e) { throw Failure(e); }
        }
    }
}
