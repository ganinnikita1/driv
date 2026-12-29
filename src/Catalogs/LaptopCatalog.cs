using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace DriverScope
{
    // These are model-wide deployment packs. Neither version nor release date
    // of a pack establishes that an individual installed driver is outdated.
    internal static class LaptopCatalog
    {
        const string LenovoCatalog = "https://download.lenovo.com/cdrt/td/catalogv2.xml";
        const string HpCatalog = "https://hpia.hpcloud.hp.com/downloads/driverpackcatalog/HP_Driverpack_Matrix_x64.html";
        const string DellCatalog = "https://downloads.dell.com/catalog/DriverPackCatalog.cab";
        const string LenovoIndex = "https://support.lenovo.com/us/en/solutions/sccm-index";
        const int XmlLimit = 16 * 1024 * 1024;

        public static void Search(ComputerSnapshot pc, List<VendorResult> results)
        {
            string brand;
            string url = Support.ForComputer(pc.Model, out brand);
            if (url == null) return;
            var fallback = new VendorResult {
                Brand = brand, Title = pc.Model, Url = url, Category = "Компьютер",
                Status = "Подбор вручную", Detail = "Укажите модель компьютера в официальном каталоге производителя."
            };
            string address = brand == "Lenovo" ? LenovoCatalog : brand == "HP" ? HpCatalog : brand == "Dell" ? DellCatalog : null;
            if (address != null)
            {
                string arch = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ??
                              Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
                if (arch == "AMD64") arch = "x64";
                if (arch != "x64" && !(brand == "Dell" && (arch == "ARM64" || arch == "x86")))
                {
                    fallback.Detail = "Для этой архитектуры Windows требуется ручная проверка.";
                }
                else
                {
                    try
                    {
                        var pack = Match(pc, brand, arch, Fetch(address));
                        if (pack != null) { results.Add(pack); return; }
                        fallback.Status = "Нет точного совпадения";
                        fallback.Detail = "В каталоге комплектов нет точного совпадения модели и версии Windows. Проверьте отдельные драйверы на сайте.";
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is WebException || ex is IOException || ex is InvalidDataException || ex is XmlException ||
                            ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception ||
                            ex is System.Security.SecurityException || ex is InvalidOperationException)) throw;
                        fallback.Status = "Каталог недоступен";
                        fallback.Detail = "Не удалось получить или прочитать каталог комплектов. Повторите поиск позже или проверьте сайт производителя.";
                    }
                }
            }
            results.Add(fallback);
        }

        static byte[] Fetch(string address)
        {
            var request = CatalogData.Request(address);
            request.UserAgent = BuildInfo.UserAgent;
            request.AllowAutoRedirect = false;
            request.Timeout = request.ReadWriteTimeout = 15000;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var stream = response.GetResponseStream())
            using (var data = new MemoryStream())
            {
                if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > XmlLimit) throw new InvalidDataException();
                var buffer = new byte[32768];
                var elapsed = Stopwatch.StartNew();
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (data.Length + n > XmlLimit || elapsed.Elapsed.TotalSeconds > 20) throw new InvalidDataException();
                    data.Write(buffer, 0, n);
                }
                return data.ToArray();
            }
        }

        // Accept only a self-contained, single-file cabinet with the expected
        // ASCII file name. Explicit output path and no archive-controlled paths.
        static byte[] DellXml(byte[] bytes)
        {
            const string entry = "DriverPackCatalog.xml";
            if (bytes.Length < 64 || Encoding.ASCII.GetString(bytes, 0, 4) != "MSCF" ||
                BitConverter.ToUInt16(bytes, 26) != 1 || BitConverter.ToUInt16(bytes, 28) != 1 ||
                (BitConverter.ToUInt16(bytes, 30) & ~4) != 0) throw new InvalidDataException();
            int offset = BitConverter.ToInt32(bytes, 16);
            if (offset < 36 || offset > bytes.Length - 17 - entry.Length ||
                BitConverter.ToUInt16(bytes, offset + 8) != 0 ||
                !String.Equals(Encoding.ASCII.GetString(bytes, offset + 16, entry.Length + 1), entry + "\0", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            int length = BitConverter.ToInt32(bytes, offset);
            if (length <= 0 || length > XmlLimit) throw new InvalidDataException();

            string folder = Path.Combine(Path.GetTempPath(), "driv-" + Guid.NewGuid().ToString("N"));
            string cab = Path.Combine(folder,"source.cab"), xml = Path.Combine(folder,entry);
            Directory.CreateDirectory(folder);
            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) throw new IOException();
                using (var stream = new FileStream(cab, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.Write(bytes, 0, bytes.Length);
                var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"expand.exe"),
                    "\"" + cab + "\" -F:" + entry + " \"" + xml + "\"") {
                        WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false, CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                using (var process = Process.Start(info))
                {
                    if (!process.WaitForExit(15000)) { process.Kill(); throw new IOException(); }
                    if (process.ExitCode != 0) throw new InvalidDataException();
                }
                if ((File.GetAttributes(xml) & FileAttributes.ReparsePoint) != 0 || new FileInfo(xml).Length != length)
                    throw new InvalidDataException();
                return File.ReadAllBytes(xml);
            }
            finally
            {
                try
                {
                    if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
                    {
                        File.Delete(xml); File.Delete(cab); Directory.Delete(folder, false);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static string Normal(string text)
        {
            return Regex.Replace(text.ToUpperInvariant(), @"[\s-]", "");
        }

        static VendorResult Pack(string brand, string title, string name, string url, string date, string os, string arch)
        {
            return new VendorResult {
                Brand = brand, Title = title, Version = name, Date = CatalogData.Date(date), Url = url, Package = true,
                Kind = "oem-pack", Category = "Компьютер", Status = "Комплект для модели",
                Detail = os + " " + arch + ". Комплект для развёртывания Windows. Приложение не запускает распаковщики. Сверьте версии отдельных драйверов."
            };
        }

        internal static VendorResult Match(ComputerSnapshot pc, string brand, string arch, byte[] catalog)
        {
            var os = Regex.Match(pc.OS ?? "", @"\AWindows (10|11)\b(?:\D+([0-9]{2}(?:H[12]|[0-9]{2})))?\s*\z", RegexOptions.IgnoreCase);
            if (!os.Success) return null;
            string windows = os.Groups[1].Value, release = os.Groups[2].Value.ToUpperInvariant();
            if (brand != "Dell" && (arch != "x64" || release.Length == 0)) return null;
            var document = new XmlDocument {XmlResolver = null};
            var settings = new XmlReaderSettings { XmlResolver = null, DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = XmlLimit, IgnoreWhitespace = true };
            using (var data = new MemoryStream(brand == "Dell" ? DellXml(catalog) : catalog))
            using (var reader = XmlReader.Create(data, settings)) document.Load(reader);
            if (brand == "Dell") return Dell(document, pc.Model, windows, arch);
            if (brand == "Lenovo") return Lenovo(document, pc, windows, release);
            if (brand == "HP") return Hp(document, pc.Model, windows, release);
            return null;
        }

        // A nested product or package must not supply a sibling's device, OS or file.
        static IEnumerable<XmlElement> OwnEntries(XmlElement owner, string tag)
        {
            foreach (XmlElement entry in owner.GetElementsByTagName(tag))
            {
                var parent=entry.ParentNode;
                while (parent!=null && parent.LocalName!=owner.LocalName) parent=parent.ParentNode;
                if (parent==owner) yield return entry;
            }
        }

        internal static VendorResult Dell(XmlDocument doc, string model, string windows, string arch)
        {
            string key = Normal(Regex.Replace(model, @"^Dell(?:\s+Inc\.?)?\s+", "", RegexOptions.IgnoreCase));
            var selections = new List<XmlElement>();
            foreach (XmlElement p in doc.GetElementsByTagName("DriverPackage"))
            {
                if (p.GetAttribute("type") != "win" || !Regex.IsMatch(p.GetAttribute("releaseID"), @"\A[A-Z0-9]{5}\z")) continue;
                if (!OwnEntries(p,"OperatingSystem").Any(e =>
                    e.GetAttribute("osCode") == "Windows" + windows && e.GetAttribute("osArch") == arch)) continue;
                if (!OwnEntries(p,"Model").Any(m =>
                    Normal(m.GetAttribute("name")) == key || Normal(m.GetAttribute("name")) == "DELL" + key)) continue;
                selections.Add(p);
            }
            var newest = selections.OrderByDescending(p => CatalogData.Stamp(p.GetAttribute("dateTime")))
                .ThenByDescending(p=>p.GetAttribute("dellVersion"), StringComparer.Ordinal).FirstOrDefault();
            if (newest == null) return null;
            string code = newest.GetAttribute("releaseID");
            var result = Pack("Dell", model + " · Dell Command Deploy", newest.GetAttribute("dellVersion") + " · " + code,
                "https://www.dell.com/support/home/en-us/drivers/driversdetails?driverid=" + code, newest.GetAttribute("dateTime"),
                "Windows " + windows, arch);
            // DriverPackMetadataInfo has its own hash for a different file.
            var hashes = newest.SelectNodes("./*[local-name()='Cryptography']/*[local-name()='Hash' and @algorithm='SHA256']")
                .OfType<XmlElement>().Select(h=>h.InnerText).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            string path = newest.GetAttribute("path");
            if (newest.GetAttribute("format") == "exe" && hashes.Length == 1 &&
                Regex.IsMatch(hashes[0], @"\A[A-Fa-f0-9]{64}\z") &&
                Regex.IsMatch(path, @"\AFOLDER[0-9]+[A-Za-z]?/[0-9]+/[a-zA-Z0-9_.-]+\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
                Regex.IsMatch(Path.GetFileName(path),@"(?<![A-Z0-9])"+code+@"(?![A-Z0-9])",RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                result.DownloadUrl = "https://downloads.dell.com/" + path;
                result.SHA256 = hashes[0];
            }
            return result;
        }

        static VendorResult Lenovo(XmlDocument doc, ComputerSnapshot pc, string windows, string release)
        {
            string model = Regex.Replace(pc.Model, @"^LENOVO\s+", "", RegexOptions.IgnoreCase).Trim();
            string type = Regex.IsMatch(model, @"\A[a-zA-Z0-9]{4,16}\z") ? model.Substring(0,4).ToUpperInvariant() : "";
            string processor = Regex.IsMatch(pc.Cpu ?? "", "AMD|Ryzen", RegexOptions.IgnoreCase) ? "AMD" :
                               Regex.IsMatch(pc.Cpu ?? "", "Intel", RegexOptions.IgnoreCase) ? "Intel" : "";
            var packages = new List<XmlElement>();
            var matchedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (XmlElement node in doc.GetElementsByTagName("Model"))
            {
                if (processor != "" && node.HasAttribute("arch") && node.GetAttribute("arch") != processor) continue;
                string title = node.GetAttribute("name").Trim();
                string shortName = Regex.Replace(title, @" Type(?: [A-Za-z0-9]{4})+$", "", RegexOptions.IgnoreCase);
                if (Normal(title) != Normal(model) && Normal(shortName) != Normal(model) &&
                    (type == "" || !OwnEntries(node,"Type").Any(t => t.InnerText == type))) continue;
                matchedNames.Add(Normal(title));
                foreach (XmlElement file in OwnEntries(node,"SCCM"))
                {
                    if (file.GetAttribute("os") != "win" + windows) continue;
                    if (file.GetAttribute("version") != release && file.GetAttribute("version") != "*") continue;
                    if (!Regex.IsMatch(file.InnerText, @"\Ahttps://download\.lenovo\.com/pccbbs/(?:[A-Za-z0-9_-]+/)+[A-Za-z0-9_-]+\.exe\z",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                    packages.Add(file);
                }
            }
            if (matchedNames.Count != 1) return null;
            var pack = packages.OrderByDescending(p => p.GetAttribute("version") == release)
                .ThenByDescending(p => CatalogData.Stamp(p.GetAttribute("date"))).FirstOrDefault();
            if (pack == null) return null;
            var result = Pack("Lenovo", ((XmlElement)pack.ParentNode).GetAttribute("name") + " · SCCM",
                Path.GetFileName(pack.InnerText), LenovoIndex, pack.GetAttribute("date"), "Windows " + windows + " " + release, "x64");
            string digest = pack.GetAttribute("crc");
            if (Regex.IsMatch(digest, @"\A[A-Fa-f0-9]{64}\z"))
            {
                result.DownloadUrl = pack.InnerText;
                result.SHA256 = digest;
            }
            return result;
        }

        static VendorResult Hp(XmlDocument doc, string model, string windows, string release)
        {
            string key = Normal(Regex.Replace(model, @"^Hewlett[ -]Packard\s+", "", RegexOptions.IgnoreCase));
            var table = doc.SelectSingleNode("//div[@id='tableDiv']/table");
            if (table == null) throw new InvalidDataException();
            var headers = table.SelectNodes(".//tr[1]/th").OfType<XmlElement>().ToList();
            string platform = "Windows " + windows + " 64-bit, " + release;
            int column = headers.FindIndex(h => h.InnerText.Trim() == platform);
            if (column <= 0 || headers.FindLastIndex(h=>h.InnerText.Trim()==platform)!=column) return null;
            VendorResult newest = null;
            DateTime latest = DateTime.MinValue;
            Version bestVersion = null;
            foreach (XmlElement row in table.SelectNodes(".//tr"))
            {
                var cells = row.SelectNodes("td");
                if (cells.Count != headers.Count || !cells[0].SelectNodes("p").OfType<XmlElement>().Any(p =>
                    Normal(p.InnerText) == key || Normal(p.InnerText) == "HP" + key)) continue;
                var links = cells[column].SelectNodes(".//a").OfType<XmlElement>().ToList();
                foreach (var link in links)
                {
                    string url = link.GetAttribute("href");
                    var note = Regex.Match(url, @"\Ahttps://ftp\.hp\.com/pub/softpaq/sp[0-9]+-[0-9]+/(sp[0-9]+)\.html\z");
                    if (!note.Success) continue;
                    string code = note.Groups[1].Value;
                    var file = links.FirstOrDefault(a => a.InnerText == code + ".exe");
                    string expected = url.Substring(0, url.Length - ".html".Length) + ".exe";
                    bool exact = file != null && file.GetAttribute("href") == expected;
                    string title = exact ? file.GetAttribute("title") : "";
                    var version = Regex.Match(title, @"Version: ([0-9A-Za-z. ]{1,32}) Release Date: ([0-9/]{10})");
                    var stamp = CatalogData.Stamp(version.Groups[2].Value);
                    var number = CatalogData.NumericVersion(version.Groups[1].Value);
                    if (newest != null && (stamp < latest || (stamp == latest &&
                        Comparer<Version>.Default.Compare(number,bestVersion) <= 0))) continue;
                    var result = Pack("HP", model + " · SoftPaq", code + (version.Success ? " · " + version.Groups[1].Value : ""),
                        url, version.Groups[2].Value, "Windows " + windows + " " + release, "x64");
                    // Anchor text alone cannot attest to the EXE's origin or product.
                    if (exact) result.DownloadUrl = expected;
                    newest = result;
                    latest = stamp;
                    bestVersion = number;
                }
            }
            return newest;
        }
    }
}
