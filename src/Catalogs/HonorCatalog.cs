using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DriverScope
{
    // The public Eurasia laptop selector supplies both lists. Match locally, then
    // request only the selected catalogue offering. Never submit a serial number.
    internal static class HonorCatalog
    {
        const string Downloads = "https://www.honor.com/eurasia/support/downloads/";
        const string Api = "https://selfservice-ap.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN/";
        const string Region = "&channelCode=MYHONORWEB&langCode=ru&country=UZ&language=ru&siteCode=ru_UZ_X";

        sealed class Result
        {
            public string responseCode { get; set; }
            public Data responseData { get; set; }
        }

        sealed class Data
        {
            public Model[] productList { get; set; }
            public Package[] detailList { get; set; }
        }

        sealed class Model
        {
            public string offeringCode { get; set; }
            public string displayName { get; set; }
            public string parentId { get; set; }
        }

        sealed class Package
        {
            public string attachmentName { get; set; }
            public string versionNumber { get; set; }
            public string updateTime { get; set; }
            public string knowTypeId { get; set; }
            public string fileSize { get; set; }
        }

        static string Fetch(string path)
        {
            const int limit = 2 * 1024 * 1024;
            var request = CatalogData.Request(Api + path + Region);
            request.Referer = Downloads;
            request.UserAgent = BuildInfo.UserAgent;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 11000;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var data = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit) throw new InvalidDataException();
                var buffer = new byte[16384];
                var deadline = DateTime.UtcNow.AddSeconds(12);
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (data.Length + n > limit || DateTime.UtcNow > deadline) throw new InvalidDataException();
                    data.Write(buffer, 0, n);
                }
                return Encoding.UTF8.GetString(data.ToArray());
            }
        }

        static Data Parse(string text)
        {
            // HONOR sometimes wraps JSON in a callback. Only parse the object.
            int start = text.IndexOf('{'), end = text.LastIndexOf('}');
            if (start < 0 || end < start) throw new InvalidDataException();
            var result = new JavaScriptSerializer { RecursionLimit = 12 }.Deserialize<Result>(text.Substring(start, end - start + 1));
            if (result == null || result.responseCode != "200" || result.responseData == null) throw new InvalidDataException();
            return result.responseData;
        }

        static string MatchCode(string label)
        {
            return Regex.Match(label ?? "", @"\b([A-Z0-9]{3,5}-[A-Z0-9]{1,14})\s*\)?\s*$", RegexOptions.IgnoreCase).Groups[1].Value.ToUpperInvariant();
        }

        static bool Similar(ComputerSnapshot pc, string code, string label)
        {
            string variant = MatchCode(label);
            if (variant.Length == 0 || !variant.StartsWith(code.Split('-')[0] + "-", StringComparison.Ordinal)) return false;
            if (variant != code && !Regex.IsMatch(code, @"-X+$") && !variant.EndsWith("-X", StringComparison.Ordinal)) return false;
            var memory = Regex.Match(label, @"\b(4|8|12|16|24|32|48|64|96)GB?\b", RegexOptions.IgnoreCase);
            if (memory.Success && pc.RamGB > 0 && Math.Abs(pc.RamGB - Int32.Parse(memory.Groups[1].Value)) > 1) return false;
            string cpu = pc.Cpu ?? "";
            if (Regex.IsMatch(label, @"\b(?:Intel|i[3579]|Ultra\s*[3579])", RegexOptions.IgnoreCase) && Regex.IsMatch(cpu, "Ryzen|AMD", RegexOptions.IgnoreCase)) return false;
            if (Regex.IsMatch(label, @"\b(?:AMD|R[3579])\b", RegexOptions.IgnoreCase) && Regex.IsMatch(cpu, "Intel", RegexOptions.IgnoreCase)) return false;
            var series = Regex.Match(label, @"\b([ir])([3579])\b", RegexOptions.IgnoreCase);
            if (series.Success && cpu.Length > 0 && !Regex.IsMatch(cpu, @"\b(i|Ryzen\s+)" + series.Groups[2].Value + @"\b", RegexOptions.IgnoreCase)) return false;
            return true;
        }

        static Device Local(ComputerSnapshot pc, string name)
        {
            string pattern = null;
            switch (name.ToUpperInvariant())
            {
                case "AMDGRAPHICS": pattern = @"^AMD Radeon"; break;
                case "INTELGRAPHICS": pattern = @"^Intel.*Graphics"; break;
                case "CAMERA": pattern = @"^Honor Camera$"; break;
                case "WDT": pattern = @"^WDTDevice$"; break;
                case "WLAN": pattern = @"Wi-Fi|Wireless LAN"; break;
                case "BT": pattern = @"Bluetooth.*(?:Adapter|Radio|Wireless)|Wireless Bluetooth"; break;
                case "FINGERPRINT": pattern = @"Fingerprint"; break;
            }
            if (pattern == null) return null;
            var devices = pc.Devices.Where(d => Regex.IsMatch(d.Name, pattern, RegexOptions.IgnoreCase)).ToList();
            return devices.Count == 1 ? devices[0] : null;
        }

        static string Page(string parentId)
        {
            if (parentId == "SPCG00016827") return "https://www.honor.com/eurasia/support/laptop/honor-magicbook-x16-plus/";
            if (parentId == "SPCG00016822") return "https://www.honor.com/eurasia/support/laptop/honor-magicbook-pro-16/";
            return Downloads;
        }

        public static void Search(ComputerSnapshot pc, List<VendorResult> results)
        {
            Search(pc,results,Fetch);
        }

        internal static void Search(ComputerSnapshot pc, List<VendorResult> results, Func<string,string> read)
        {
            if (!Regex.IsMatch(pc.Model ?? "", @"^HONOR\b", RegexOptions.IgnoreCase)) return;
            var info = new VendorResult { Brand = "HONOR", Title = pc.Model, Url = Downloads, Category = "Ноутбук",
                Status = "Сверьте модель", Detail = "Точную конфигурацию определить не удалось. Выберите модель в каталоге HONOR." };
            string code = MatchCode(pc.Model);
            if (code.Length == 0) { results.Add(info); return; }
            try
            {
                var models = Parse(read("ccpc/queryNewCommodityList/1000?productLevel=lv5&productId=CMCG10000120&countryCode=UZ")).productList;
                if (models == null || models.Length == 0) throw new InvalidDataException();
                var matches = models.Where(m => m != null && !String.IsNullOrEmpty(m.displayName) && m.displayName.Length <= 250 &&
                    Similar(pc, code, m.displayName)).ToList();
                var exact = matches.Where(m => MatchCode(m.displayName) == code).ToList();
                if (exact.Count > 0) matches = exact;
                if (matches.Count != 1)
                {
                    if (matches.Count > 1)
                    {
                        if (matches.All(m => m.parentId == matches[0].parentId)) info.Url = Page(matches[0].parentId);
                        info.Detail = "В каталоге несколько конфигураций с этим кодом. Сверьте модель, процессор, ОЗУ и объём диска на сайте HONOR.";
                    }
                    results.Add(info);
                    return;
                }
                var model = matches[0];
                if (!Regex.IsMatch(model.offeringCode ?? "", @"\AOFFE[0-9]{6,12}\z")) throw new InvalidDataException();
                string page = info.Url = Page(model.parentId);
                var packages = Parse(read("knowledgeBase/getServicePolicy/1000?knowTypeId=63&orderType=1&page=1&pageSize=999&offeringCode=" +
                    model.offeringCode + "&driverDown=true&cflag=1&areaCode=UZ")).detailList;
                if (packages == null) throw new InvalidDataException();
                var list = new List<VendorResult>();
                // Preserve distinct hardware variants for manual review, newest first.
                foreach (var item in packages.Where(p=>p!=null).OrderByDescending(p=>CatalogData.Stamp(p.updateTime))
                    .ThenByDescending(p=>CatalogData.NumericVersion(p.versionNumber)))
                {
                    if (item == null || String.IsNullOrEmpty(item.attachmentName) || String.IsNullOrEmpty(item.versionNumber) ||
                        item.attachmentName.Length > 250 || item.versionNumber.Length > 100 ||
                        item.knowTypeId == "630" || item.knowTypeId == "6310" ||
                        Regex.IsMatch(item.attachmentName, @"(?<![A-Z0-9])BIOS|PC[\s_-]*Manager",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                    string name = Regex.Split(item.attachmentName, @"[ _]\d+")[0].Replace('_',' ');
                    var target = Local(pc, name);
                    string current = target == null ? "" : target.Version;
                    string status = "Сверьте модель";
                    Version oldVersion, newVersion;
                    bool firmwareLabel = item.attachmentName.IndexOf("firmware", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (firmwareLabel) status = "Архив с пометкой Firmware";
                    else if (Version.TryParse(current, out oldVersion) && Version.TryParse(item.versionNumber, out newVersion))
                        status = (newVersion > oldVersion ? "Номер выше" : newVersion == oldVersion ? "Номера совпадают" : "Номер ниже") + " · сверьте модель";
                    list.Add(new VendorResult {
                        Brand = "HONOR", Package = true, Url = page, Category = target == null ? "Пакет HONOR" : target.Category,
                        Title = target == null ? name : target.Name, Current = current, Version = item.versionNumber, DeviceId = target == null ? "" : target.Id,
                        Date = CatalogData.Date(item.updateTime), Status = status,
                        Detail = "Предполагаемая модель — " + model.displayName.Trim() + ". Файл " + item.attachmentName +
                            (String.IsNullOrWhiteSpace(item.fileSize) ? "" : " (" + item.fileSize + ")") +
                            ". Для проверки выберите эту конфигурацию на сайте HONOR. " +
                            (firmwareLabel ? "Назначение архива требует проверки. Сравнение с версией драйвера отключено." :
                                             "Версии пакета и драйвера могут различаться.")
                    });
                }
                if (list.Count > 0) { results.AddRange(list); return; }
                info.Status = "Нет пакетов драйверов";
                info.Detail = "В каталоге не найдены отдельные драйверы для предполагаемой модели " + model.displayName.Trim() + ".";
            }
            catch (Exception)
            {
                info.Status = "Каталог недоступен";
                info.Detail = "Не удалось получить или прочитать каталог HONOR. Повторите поиск позже или проверьте сайт вручную.";
            }
            results.Add(info);
        }
    }
}
