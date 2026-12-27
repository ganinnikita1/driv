using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace DriverScope
{
    // WUA decides applicability. Local ID matching is an additional check and
    // provides the current version to show next to each offer.
    internal sealed class Review
    {
        public DriverOffer Offer { get; private set; }
        public List<Device> Devices { get; private set; }
        public bool Offline { get; private set; }
        public bool CompatibleOnly { get; private set; }
        public string Block { get; private set; }
        public string Warning { get; private set; }
        public bool Allowed { get { return Block.Length == 0; } }
        public string Title { get { return Offer.Title.Length > 0 ? Offer.Title : Offer.Model; } }
        public string Source { get { return Offer.Optional ? "Необязательный" : "Windows Update"; } }
        public string Target
        {
            get
            {
                if (Devices.Count == 0) return "Нет совпадения по идентификатору оборудования";
                return (Offline ? "Не подключено   ·   " : "") + Devices[0].Name +
                    (Devices.Count > 1 ? "   +" + (Devices.Count - 1) : "");
            }
        }
        public string Summary
        {
            get
            {
                string now = String.Join(", ", Devices.Select(d => d.Version).Where(s => s != "").Distinct());
                if (now.Length > 42) now = "несколько версий";
                string versions = (now == "" ? "" : now + "   →   ") + Show(Offer.Version);
                return "Версия  " + versions + (Offer.Date == "" ? "" : "      •      " + Offer.Date) +
                    (Offer.Bytes <= 0 ? "" : "      •      до " + Size(Offer.Bytes));
            }
        }
        public string Note { get { return Allowed ? Warning : Block; } }
        public string Action { get { return Allowed ? "Проверить и установить" : "Подробнее"; } }

        public static string Show(string s) { return String.IsNullOrWhiteSpace(s) ? "—" : s; }

        public static string Size(long bytes)
        {
            if (bytes < 1024 * 1024) return Math.Ceiling(bytes / 1024.0) + " КБ";
            return (bytes / (1024.0 * 1024.0)).ToString("0.#") + " МБ";
        }

        static bool Match(string[] ids, string id)
        {
            return id != "" && ids.Any(s => String.Equals(s.Trim(), id, StringComparison.OrdinalIgnoreCase));
        }

        public Review(ComputerSnapshot pc, DriverOffer offer)
        {
            Offer = offer;
            Block = Warning = "";
            string id = offer.HardwareId.Trim();
            Devices = pc.Devices.Where(d => Match(d.HardwareIds, id)).ToList();
            if (Devices.Count == 0)
            {
                var old = pc.Disconnected.Where(d => Match(d.HardwareIds, id)).ToList();
                var compatible = pc.Devices.Where(d => Match(d.CompatibleIds, id)).ToList();
                if (old.Count > 0) { Devices = old; Offline = true; }
                else if (compatible.Count > 0) { Devices = compatible; CompatibleOnly = true; }
                else
                {
                    Devices = pc.Disconnected.Where(d => Match(d.CompatibleIds, id)).ToList();
                    Offline = Devices.Count > 0;
                }
            }

            if (Offline)
            {
                Version packageVersion;
                bool lower = Version.TryParse(offer.Version, out packageVersion) && Devices.Any(d =>
                {
                    Version previous;
                    return Version.TryParse(d.Version, out previous) && packageVersion < previous;
                });
                Block = lower ? "Устройство не подключено. Номер версии пакета ниже сохранённого в Windows."
                              : "Подключите устройство и повторите поиск.";
            }
            else if (Devices.Count == 0) Block = "Установка недоступна. Не удалось подтвердить, для какого устройства этот пакет.";
            else if (CompatibleOnly && Devices.Count > 1) Block = "Общий идентификатор подходит нескольким устройствам. Проверьте пакет в параметрах Windows.";
            else
            {
                foreach (var d in Devices)
                {
                    DateTime currentDate, offeredDate;
                    Version current, offered;
                    bool dates = DateTime.TryParseExact(d.Date, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out currentDate);
                    dates &= DateTime.TryParseExact(offer.Date, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out offeredDate);
                    bool versions = Version.TryParse(d.Version, out current);
                    versions &= Version.TryParse(offer.Version, out offered);
                    if (dates && offeredDate < currentDate)
                        Block = "Дата пакета раньше даты установленного драйвера. Автоматическая замена заблокирована.";
                    else if (versions && offered < current)
                        Block = "Номер версии ниже установленного. Автоматическая замена заблокирована.";
                    else if (versions && offered == current && (!dates || offeredDate == currentDate))
                        Block = "Эта версия уже установлена.";
                    if (!versions || !dates) Warning = "Данные о версии или дате неполные. Сверьте сведения о пакете.";
                    if (Block != "") break;
                }
                if (CompatibleOnly) Warning += " Совпадение по совместимому идентификатору.";
                if (Devices.Any(d => String.Equals(d.ClassName, "Firmware", StringComparison.OrdinalIgnoreCase)) ||
                    (offer.ClassName + " " + offer.Title).IndexOf("firmware", StringComparison.OrdinalIgnoreCase) >= 0)
                    Block = "INF не сохраняет прошивку. Для её обновления используйте средства производителя.";
                Warning = Warning.Trim();
            }
        }
    }

    internal sealed class DeviceRow
    {
        public Device Item { get; private set; }
        public bool Offline { get; private set; }
        public List<Review> Packages { get; private set; }
        public bool Problem { get { return !Offline && Item.ErrorCode != 0; } }
        public string Provider { get { return Review.Show(Item.Provider); } }
        public string Version { get { return Review.Show(Item.Version); } }
        public string Date { get { return Review.Show(Item.Date); } }
        public string Subtitle
        {
            get {
                if (String.IsNullOrWhiteSpace(Item.Provider)) return Item.Category;
                return String.IsNullOrWhiteSpace(Item.Category) ? Item.Provider : Item.Category + "  ·  " + Item.Provider;
            }
        }
        public string StatusFill { get { return Offline ? "#F0F0F3" : Problem ? "#FFF2DD" : Packages.Any(p => p.Allowed) ? "#E6F1FF" : "#E8F8EF"; } }
        public string Label
        {
            get
            {
                if (Offline) return "Не подключено";
                if (Item.ErrorCode == 28) return "Нет драйвера";
                if (Item.ErrorCode == 22) return "Отключено";
                if (Problem) return "Код " + Item.ErrorCode;
                if (Packages.Any(p => p.Allowed)) return "Есть пакет";
                return "Работает";
            }
        }
        public string Color { get { return Offline ? "#62636F" : Problem ? "#975100" : Packages.Any(p => p.Allowed) ? "#275BE0" : "#087645"; } }
        public string Dot { get { return Offline ? "#9AA9BC" : Problem ? "#F09C21" : Packages.Any(p => p.Allowed) ? "#3873FB" : "#23B56B"; } }

        public int Priority { get; private set; }
        public string Icon { get; private set; }
        public string Tint { get; private set; }
        public string Ink { get; private set; }
        public string Index { get; private set; }
        public DeviceRow(Device d, bool offline, List<Review> packages)
        {
            Item = d;
            Offline = offline;
            Packages = packages.Where(p => p.Devices.Contains(d)).ToList();
            Index = String.Join(" ", d.Name, d.Provider, d.Manufacturer, d.Version, d.Category, d.ClassName, d.Date,
                d.Inf, d.Id, String.Join(" ", d.HardwareIds), String.Join(" ", d.CompatibleIds));
            Tint = "#54B9FF"; Ink = "#0068EA";
            switch (d.ClassName.ToUpperInvariant())
            {
                case "DISPLAY": Priority = 1; Icon = "\uE7F4"; Tint = "#748AFF"; Ink = "#4048DA"; break;
                case "NET": Priority = 2; Icon = "\uE968"; Tint = "#4CDFBD"; Ink = "#009685"; break;
                case "DISKDRIVE": case "SCSIADAPTER": Priority = 3; Icon = "\uEDA2"; Tint = "#9CA7B5"; Ink = "#525E70"; break;
                case "MEDIA": case "AUDIOENDPOINT": Priority = 4; Icon = "\uE767"; Tint = "#C798FF"; Ink = "#7841E1"; break;
                case "BLUETOOTH": Priority = 5; Icon = "\uE702"; break;
                case "CAMERA": case "IMAGE": Priority = 6; Icon = "\uE722"; Tint = "#FFB058"; Ink = "#F1603C"; break;
                case "BIOMETRIC": Priority = 7; Icon = "\uE928"; break;
                case "MONITOR": Priority = 8; Icon = "\uE7F4"; Tint = "#748AFF"; Ink = "#4048DA"; break;
                case "BATTERY": Priority = 9; Icon = "\uE83F"; Tint = "#65DC89"; Ink = "#0A9149"; break;
                case "PROCESSOR": case "FIRMWARE": Priority = 10; Icon = "\uE950"; break;
                case "KEYBOARD": Priority = 11; Icon = "\uE765"; break;
                case "MOUSE": case "HIDCLASS": Priority = 12; Icon = "\uE962"; break;
                case "USB": Priority = 13; Icon = "\uE88E"; break;
                case "PRINTER": case "PRINTQUEUE": Priority = 14; Icon = "\uE749"; break;
                default: Priority = 15; Icon = "\uE975"; Tint = "#A0ACBD"; Ink = "#5C6577"; break;
            }
            if (Priority == 2 && new[] { "Wi-Fi", "WiFi", "WLAN", "Wireless" }
                .Any(term => (d.Name ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                Icon = "\uE701";
            if (Problem) { Tint = "#FFBD4B"; Ink = "#F27A05"; Icon = "\uE7BA"; }
        }
    }

    internal static class Report
    {
        static string Field(string s)
        {
            s = (s ?? "").Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
            string trimmed = s.TrimStart();
            if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) s = "'" + s;
            return "\"" + s.Replace("\"","\"\"") + "\"";
        }

        public static void Write(string file, IEnumerable<DeviceRow> rows, List<Review> offers, bool checkedOnline)
        {
            using (var csv = new StreamWriter(file, false, new UTF8Encoding(true)))
            {
                csv.WriteLine("Устройство;Категория;Подключено;Поставщик;Версия;Дата;INF;Подпись;Код проблемы;ИД оборудования;Предложения Windows Update");
                foreach (var row in rows)
                {
                    Device d = row.Item;
                    csv.WriteLine(String.Join(";", new[] {d.Name, d.Category, row.Offline ? "Нет" : "Да", d.Provider, d.Version,
                        d.Date, d.Inf, d.Signed == null ? "" : d.Signed.Value ? "Да" : "Нет", row.Offline ? "" : d.ErrorCode.ToString(),
                        d.HardwareIds.FirstOrDefault(), checkedOnline ? String.Join(" | ", row.Packages.Select(p => p.Title)) : "Нет данных"}.Select(Field)));
                }
                foreach (var p in offers.Where(p => p.Devices.Count == 0))
                    csv.WriteLine("Без совпадения;;;;;;;;;" + Field(p.Offer.HardwareId) + ";" + Field(p.Title));
            }
        }
    }
}
