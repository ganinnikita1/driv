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
        internal int Deployment { get; set; }
        internal bool BrowseOnly { get; set; }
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

        private static IEnumerable<object> Candidates(dynamic session, DriverOffer approved = null,
                                                      CancellationToken cancel = default(CancellationToken))
        {
            dynamic searcher = session.CreateUpdateSearcher();
            // A WUA update reports IsInstalled as of the search that returned it.
            // Re-evaluate the exact revision locally after lengthy user or device checks.
            string criteria = Criteria;
            searcher.Online = approved == null;
            if (approved != null)
                criteria += " AND UpdateID='" + approved.Id.ToString("D") + "' AND RevisionNumber=" +
                    approved.Revision.ToString(CultureInfo.InvariantCulture);
            // Retain the system's configured server, including WSUS on managed PCs.
            searcher.IncludePotentiallySupersededUpdates = false;
            cancel.ThrowIfCancellationRequested();
            dynamic result = searcher.Search(criteria);
            cancel.ThrowIfCancellationRequested();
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
                cancel.ThrowIfCancellationRequested();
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
            int deployment = update.DeploymentAction;
            bool browseOnly = update.BrowseOnly;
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
                Deployment = deployment,
                BrowseOnly = browseOnly,
                Optional = deployment == OptionalInstallation || browseOnly,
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

        // A confirmation applies only to the same driver, target and installation mode.
        // EulaText normally disappears from the offer after WUA accepts the license.
        private static object Refresh(object session, DriverOffer approved, bool beforeLicense, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (dynamic selected in Candidates(session, approved, cancel))
            {
                cancel.ThrowIfCancellationRequested();
                if (!Matches((object)selected,approved.Id,approved.Revision)) continue;
                var current=Describe((object)selected);
                if (current.Title==approved.Title && current.Date==approved.Date &&
                    String.Equals(current.HardwareId,approved.HardwareId,StringComparison.OrdinalIgnoreCase) &&
                    current.ClassName==approved.ClassName &&
                    current.Manufacturer==approved.Manufacturer && current.Model==approved.Model &&
                    current.Deployment==approved.Deployment && current.BrowseOnly==approved.BrowseOnly &&
                    (beforeLicense ? current.Eula==approved.Eula : (bool)selected.EulaAccepted)) return selected;
                break;
            }
            cancel.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Пакет больше недоступен или его условия изменились. Повторите поиск обновлений.");
        }

        private static void CheckResult(string operation, dynamic result, dynamic item)
        {
            int overall = result.ResultCode;
            int individual = item.ResultCode;
            int packageCode = item.HResult;
            int overallCode = result.HResult;
            if (overall == Succeeded && individual == Succeeded && overallCode>=0 && packageCode>=0) return;
            int hr = packageCode<0 || (overallCode>=0 && packageCode!=0) ? packageCode : overallCode;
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
                foreach (dynamic update in Candidates((object)session,null,cancel))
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
                cancel.ThrowIfCancellationRequested();
                if (!confirm(offer)) throw new OperationCanceledException("Установка отменена.");
                EnsureReady((object)installer, create);
                selected = Refresh((object)session,offer,true,cancel);
                EnsureReady((object)installer, create);
                cancel.ThrowIfCancellationRequested();
                if (needsEula) selected.AcceptEula();
                if (!(bool)selected.EulaAccepted)
                    throw new InvalidOperationException("Windows не подтвердила принятие условий пакета.");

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

                cancel.ThrowIfCancellationRequested();
                EnsureReady((object)installer, create);
                status("Проверяем устройство перед установкой…");
                cancel.ThrowIfCancellationRequested();
                if (beforeInstall!=null) beforeInstall();
                cancel.ThrowIfCancellationRequested();
                // The device check can take time. Recheck WUA after it returns.
                EnsureReady((object)installer, create);
                selected = Refresh((object)session,offer,false,cancel);
                if (!(bool)selected.IsDownloaded)
                    throw new InvalidOperationException("Состояние пакета изменилось. Повторите поиск обновлений.");
                dynamic installBatch = create("UpdateColl");
                installBatch.Add(selected);
                installer.Updates = installBatch;
                installer.AllowSourcePrompts = false;
                EnsureReady((object)installer, create);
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
