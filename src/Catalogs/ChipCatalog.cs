using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace DriverScope
{
    // Product pages, model lists and release notes must come from the same
    // fresh scan. Do not silently reuse a locally cached response on failure.
    internal static class CatalogData
    {
        internal static HttpWebRequest Request(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.CachePolicy = new HttpRequestCachePolicy(HttpRequestCacheLevel.NoCacheNoStore);
            request.Headers[HttpRequestHeader.CacheControl] = "no-cache, no-store, max-age=0";
            request.Headers[HttpRequestHeader.Pragma] = "no-cache";
            return request;
        }

        static readonly string[] Formats = { "yyyy-MM-dd", "yyyyMMdd", "yyyy/M/d", "M/d/yyyy", "MMM d, yyyy",
            "MMMM d, yyyy", "yyyy/M/d H:mm:ss", "yyyy-MM-ddTHH:mm:ssK", "yyyy-MM-ddTHH:mm:ss.FFFFFFFK" };

        internal static DateTime Stamp(string value)
        {
            DateTime stamp;
            return DateTime.TryParseExact(value,Formats,CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AdjustToUniversal,out stamp) ? stamp : DateTime.MinValue;
        }

        internal static string Date(string value)
        {
            var stamp = Stamp(value);
            return stamp==DateTime.MinValue ? "" : stamp.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }

        internal static Version NumericVersion(string text)
        {
            Version number;
            return Version.TryParse(text,out number) ? number : null;
        }
    }

    // Only public catalogue pages and NVIDIA model lists are fetched here.
    // Product slugs are built from constrained model names, never instance IDs.
    internal static class ChipCatalog
    {
        const string AmdRoot = "https://www.amd.com/en/support/downloads/drivers.html/";
        const string NvRoot = "https://www.nvidia.com/Download/";
        const string IntelRoot = "https://www.intel.com/content/www/us/en/download/";
        const string OemHint = "На ноутбуке сначала проверьте версию производителя компьютера.";
        const string Different = "Номер пакета и версия драйвера Windows могут различаться.";
        const int Limit = 2 * 1024 * 1024;
        static readonly TimeSpan MatchLimit = TimeSpan.FromMilliseconds(600);

        static Match Find(string text, string pattern)
        {
            return Regex.Match(text ?? "", pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchLimit);
        }

        static Match UniqueLink(string block, string pattern)
        {
            var first=Find(block,pattern);
            if (!first.Success) return first;
            for (var next=first.NextMatch();next.Success;next=next.NextMatch())
                if (next.Groups[1].Value!=first.Groups[1].Value) return Match.Empty;
            return first;
        }

        static string ReadPage(string url)
        {
            var req = CatalogData.Request(url);
            req.UserAgent = BuildInfo.UserAgent;
            req.AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip;
            req.Timeout = req.ReadWriteTimeout = 7000;
            req.AllowAutoRedirect = false;
            using (var res = (HttpWebResponse)req.GetResponse())
            {
                if (res.StatusCode != HttpStatusCode.OK || res.ContentLength > Limit ||
                    !Find(res.ContentType, @"^(text/(html|xml)|application/(xml|xhtml\+xml|json))\b").Success)
                    throw new InvalidDataException();
                using (var stream = res.GetResponseStream())
                using (var data = new MemoryStream())
                {
                    byte[] buf = new byte[16384];
                    int n;
                    DateTime deadline = DateTime.UtcNow.AddSeconds(9);
                    while ((n = stream.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (data.Length + n > Limit || DateTime.UtcNow > deadline) throw new InvalidDataException();
                        data.Write(buf, 0, n);
                    }
                    return Encoding.UTF8.GetString(data.ToArray()).TrimStart('\uFEFF');
                }
            }
        }

        static bool AmdWhql(Match package)
        {
            // Validate the label attached to this release, not arbitrary text on the same card.
            return Find(package.Groups["channel"].Value,@"\A\s+WHQL(?:\s+(?:Recommended|\(Recommended\)))?\s*\z").Success;
        }

        // Only compare entries already scoped to one product, platform and driver family.
        // Preserve the publisher's order when dates and numeric versions cannot distinguish them.
        static Match Newest(string text, string pattern, int versionGroup, int dateGroup, bool preferWhql=false)
        {
            return Regex.Matches(text,pattern,RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,MatchLimit)
                .Cast<Match>().OrderByDescending(m=>preferWhql && AmdWhql(m))
                .ThenByDescending(m=>CatalogData.Stamp(m.Groups[dateGroup].Value))
                .ThenByDescending(m=>CatalogData.NumericVersion(m.Groups[versionGroup].Value))
                .FirstOrDefault() ?? Match.Empty;
        }

        static void SetPackage(VendorResult item, string title, string version, string date, string note)
        {
            item.Title = title;
            item.Version = version;
            item.Date = CatalogData.Date(date);
            item.Detail = note;
            item.Status = "Пакет на сайте";
            item.Package = true;
        }

        static string Clean(string name)
        {
            return Regex.Replace(WebUtility.HtmlDecode(name ?? ""), @"™|®|\((?:tm|r)\)", "", RegexOptions.IgnoreCase).Trim();
        }

        // Vendor pages show rounded sizes. Do not use this estimate for byte validation.
        static long Estimate(string text)
        {
            var size = Find(text, @"^([0-9]{1,5}(?:\.[0-9]{1,3})?)\s*(MB|GB)$");
            if (!size.Success) return 0;
            double value = Double.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture);
            return (long)(value * (size.Groups[2].Value.ToUpperInvariant() == "GB" ? 1000000000d : 1048576d));
        }

        static string AmdModel(string cpu, string gpu)
        {
            Match rx = Find(gpu, @"^(?:AMD )?Radeon RX ([5-9]\d{3})(?:\s*(XT|XTX|GRE|M|S|M XT))?$");
            if (rx.Success)
            {
                string series = rx.Groups[1].Value.Substring(0,1)+"000";
                string suffix = rx.Groups[2].Value.ToLowerInvariant().Replace(' ','-');
                return "graphics/radeon-rx/radeon-rx-" + series + "-series/amd-radeon-rx-" +
                    rx.Groups[1].Value + (suffix != "" ? "-" + suffix : "") + ".html";
            }
            if (!Find(gpu, @"^(?:AMD )?Radeon (?:\d{3,4}M(?: Graphics)?|(?:Vega \d+ )?Graphics)$").Success) return "";
            var model = Find(cpu, @"\bRyzen ([3579]) ([1-9]\d{3}(?:[A-Z]{0,3}|X3D))\b");
            if (model.Success)
                return "processors/ryzen/ryzen-" + model.Groups[2].Value.Substring(0,1) + "000-series/amd-" +
                    model.Value.ToLowerInvariant().Replace(' ','-') + ".html";
            model = Find(cpu, @"\bRyzen AI [3579] (?:HX )?([34]\d{2})\b");
            return model.Success ? "processors/ryzen/ryzen-ai-" + model.Groups[1].Value.Substring(0,1) + "00-series/amd-" +
                model.Value.ToLowerInvariant().Replace(' ','-') + ".html" : "";
        }

        static void Amd(VendorResult item, Device d, ComputerSnapshot pc, int os, Func<string,string> read)
        {
            string model = AmdModel(Clean(pc.Cpu), Clean(d.Name));
            if (model == "") return;
            string url = AmdRoot + model;
            string html = read(url);
            var header = Find(html, @"<h1[^>]*>\s*([^<>]{1,90}?)\s+Drivers and Downloads");
            string product = Clean(header.Groups[1].Value);
            if (!header.Success || !model.EndsWith("/" + product.ToLowerInvariant().Replace(' ','-') + ".html",StringComparison.Ordinal)) return;
            var gpu = Find(Clean(d.Name), @"Radeon (\d{3,4}M)\b");
            if (gpu.Success && !Find(html, @"Graphics Model(?:(?!<dt\b|</dd>|</div>)[\s\S]){1,500}?\b" + gpu.Groups[1].Value + @"\b").Success) return;
            item.Url = url;
            var system = Find(html, @"Windows " + os + @"\s*-\s*64-Bit Edition");
            if (!system.Success) return;
            string panel = html.Substring(system.Index + system.Length);
            var end = Find(panel, @"<button[^>]{0,400}accordion-button|\bWindows (?:10|11)\s*-\s*64-Bit Edition");
            if (end.Success) panel = panel.Substring(0,end.Index);
            var package = Newest(panel, @"<h4>\s*AMD Software:\s*Adrenalin Edition\s*</h4>(?:(?!<h4\b|</?article\b)[\s\S]){0,500}?<p>Adrenalin\s+(\d{1,3}\.\d{1,3}\.\d{1,3})\b(?<channel>[^<]*)</p>(?:(?!<h4\b|</?article\b)[\s\S]){0,600}?Release Date</strong>\s*<p>\s*(\d{4}-\d\d-\d\d)\s*</p>",1,2,true);
            if (!package.Success) return;
            SetPackage(item, "AMD Software Adrenalin · " + product, package.Groups[1].Value, package.Groups[2].Value,
                d.Name + " · Windows " + os + " x64. " + Different + " " + OemHint);

            // Associate the full package with this exact Windows accordion only.
            // AMD also publishes a small web installer and a separate multi-GPU build.
            string block = panel.Substring(package.Index+package.Length);
            var next = Find(block,@"<h4\b|</?article\b");
            if (next.Success) block = block.Substring(0,next.Index);
            if (pc.Devices.Count(dev => String.Equals(dev.ClassName,"Display",StringComparison.OrdinalIgnoreCase)
                && (Find(dev.Name,@"\bRadeon\b").Success || Find(dev.Provider,@"^(?:AMD|Advanced Micro Devices)\b").Success)) > 1)
            {
                item.Detail = "Обнаружено несколько видеоадаптеров AMD. Проверьте совместный пакет на сайте производителя.";
                return;
            }
            if (item.Date=="" || !AmdWhql(package) || (os == 10 && Environment.OSVersion.Version.Build < 19044)) return;
            var installer = UniqueLink(block,@"<a\s+href=""(https://drivers\.amd\.com/drivers/whql-amd-software-adrenalin-edition-" +
                Regex.Escape(item.Version) + @"-win(?:10|11|10-win11)-[a-z]\.exe)""\s+aria-label=""Download AMD Software: Adrenalin Edition""");
            if (!installer.Success || !Find(installer.Groups[1].Value, @"-win(?:" + os + @"|10-win11)-[a-z]\.exe$").Success) return;
            var size = Find(package.Value,@"File Size</strong>\s*<p>\s*([0-9.]+\s*(?:MB|GB))\s*</p>");

            // Release notes can describe two Windows display drivers and a separate NPU.
            // Use only matching Adrenalin display entries. Never infer a particular INF
            // from a marketing release number or count the NPU as a display version.
            var notes = UniqueLink(block,@"href=""(/en/resources/support-articles/release-notes/RN-RAD-WIN-" +
                Regex.Escape(item.Version.Replace('.','-')) + @"(?:-polaris-vega)?\.html)""");
            if (!notes.Success) return;
            string release = Clean(read("https://www.amd.com" + notes.Groups[1].Value));
            if (!Find(release, @"<h1>\s*AMD Software: Adrenalin Edition\s+" + Regex.Escape(item.Version) + @"(?=\s|<)").Success) return;
            if (model.StartsWith("processors/",StringComparison.Ordinal))
            {
                if (!Find(release,@"AMD Ryzen (?:AI Series )?Processors with Radeon Graphics").Success) return;
            }
            else
            {
                var rx = Find(d.Name,@"\bRX\s+(\d{4})\s*([MS]?)");
                if (!rx.Success || !Find(release,@"<td>AMD Radeon RX [^<]{0,85}\b" + rx.Groups[1].Value + rx.Groups[2].Value + @"\b").Success) return;
            }
            var versions = new List<Version>();
            var entries = Regex.Matches(release,@"<li>AMD Software: Adrenalin Edition\s+" + Regex.Escape(item.Version) +
                @"\s+Driver Version [^<]{1,500}</li>",RegexOptions.IgnoreCase,MatchLimit);
            if (entries.Count != Regex.Matches(release,@"Windows Driver Store Version\b",RegexOptions.IgnoreCase,MatchLimit).Count) return;
            foreach (Match row in entries)
            {
                var native = Find(row.Value,@"Windows Driver Store Version\s+([0-9]+(?:\.[0-9]+){3})(?=[\s)<])");
                Version version;
                if (!Find(row.Value,@"Windows\s+" + os + @"\b").Success || !Version.TryParse(native.Groups[1].Value,out version)) return;
                if (!versions.Contains(version)) versions.Add(version);
            }
            if (versions.Count==0) return;
            item.DownloadBytes = Estimate(size.Groups[1].Value);
            item.DownloadUrl = installer.Groups[1].Value;
            item.Kind = "amd-exe";
            Version current;
            item.NativeChoices=String.Join("|",versions.OrderBy(v=>v).Select(v=>v.ToString()));
            if (versions.Count == 1) item.NativeVersion = versions[0].ToString();
            else if (versions.Count > 1 && Version.TryParse(item.Current,out current) && versions.Min() > current)
                item.NativeFloor = versions.Min().ToString();
        }

        static string NvidiaId(int type, string parent, Func<string,bool> match, Func<string,string> read)
        {
            string xml = read(NvRoot + "API/lookupValueSearch.aspx?TypeID=" + type + "&ParentID=" + parent);
            var list = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(new StringReader(xml),new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null }))
                list.Load(reader);
            string id = "";
            foreach (XmlNode row in list.SelectNodes("/LookupValueSearch/LookupValues/LookupValue"))
            {
                if (row["Name"] == null || row["Value"] == null || !match(row["Name"].InnerText.Trim())) continue;
                if (id != "" || (row.Attributes["ParentID"]!=null && row.Attributes["ParentID"].Value!=parent) ||
                    !Find(row["Value"].InnerText,@"\A[0-9]{1,8}\z").Success) return "";
                id = row["Value"].InnerText;
            }
            return id;
        }

        static string NvName(string text)
        {
            return Regex.Replace(Clean(text), @"^(?:NVIDIA )?GeForce\s+|\s+", "", RegexOptions.IgnoreCase).ToUpperInvariant();
        }

        static void Nvidia(VendorResult item, Device d, int os, Func<string,string> read)
        {
            var gpu = Find(d.Name, @"\bGeForce\s+(?:RTX|GTX|GT)\s+([1-9][0-9])\d{2}\b");
            if (!gpu.Success) return;
            string series = gpu.Groups[1].Value;
            bool notebook = Find(d.Name,@"\bLaptop\b|\bNotebook\b").Success;
            Func<string,bool> sameFamily = name => Find(name,@"\b" + series + @" Series\b").Success &&
                Find(name,@"\bNotebooks?\b").Success == notebook;
            string family = NvidiaId(2, "1", sameFamily, read);
            if (family == "") return;
            string product = NvidiaId(3, family, name => NvName(name) == NvName(d.Name), read);
            if (product == "") return;
            string html = read(NvRoot + "processFind.aspx?psid=" + family + "&pfid=" + product +
                "&osid=" + (os == 11 ? "135" : "57") + "&lid=1&whql=1&lang=en-us&dtcid=1&dtid=1");
            var driver = Newest(html,@"//www\.nvidia\.com/download/driverResults\.aspx/(\d{1,9})/en-us['""]>GeForce Game Ready Driver</a>[^<]{0,30}<sup[^>]*>WHQL</sup>(?:(?!</?tr\b|<a\b|<td\b)[\s\S]){0,180}?<td[^>]*>\s*(\d{3,4}\.\d\d)\s*</td>\s*<td[^>]*>([A-Za-z]+ \d{1,2}, \d{4})\s*</td>",2,3);
            if (!driver.Success) return;
            item.Url = "https://www.nvidia.com/en-us/drivers/details/" + driver.Groups[1].Value + "/";
            SetPackage(item,"GeForce Game Ready WHQL · " + d.Name,driver.Groups[2].Value,driver.Groups[3].Value,
                "Windows " + os + " x64. " + Different + (notebook ? " " + OemHint : ""));
            if (item.Date=="") return;

            string json = read("https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?" +
                "func=DriverManualLookup&psid=" + family + "&pfid=" + product + "&osID=" + (os == 11 ? "135" : "57") +
                "&languageCode=1033&beta=0&isWHQL=1&dltype=-1&sort1=0&numberOfResults=1&dch=1");
            object lookup;
            try { lookup = new JavaScriptSerializer {MaxJsonLength=Limit,RecursionLimit=20}.DeserializeObject(json); }
            catch (ArgumentException) { return; }
            catch (InvalidOperationException) { return; }
            var ids = Value(lookup,"IDS") as object[];
            if (Value(lookup,"Success") as string != "1" || ids == null || ids.Length != 1) return;
            var info = Value(ids[0],"downloadInfo");
            Func<string,string> field = key => Value(info,key) as string ?? "";
            Func<string,bool> sameOs = value => Find(WebUtility.UrlDecode(value),@"\AWindows " + os + @"(?: 64-bit)?\z").Success;
            if (field("ID") != driver.Groups[1].Value || field("Version") != item.Version || field("DetailsURL") != item.Url ||
                field("IsWHQL") != "1" || field("IsBeta") != "0" || field("HasNetInst") != "0" || field("IsActive") != "1" ||
                field("IsEmailRequired") != "0" || field("Is64Bit") != "1" || field("IsDC") != "1" ||
                WebUtility.UrlDecode(field("Name")) != "GeForce Game Ready Driver" ||
                !sameOs(field("OSName"))) return;
            // Some feeds omit secondary fields. When present they must agree
            // with the product lookup, the WHQL row and the selected x64 OS.
            if ((Value(info,"Success")!=null && field("Success")!="1") ||
                (Value(info,"DownloadTypeID")!=null && field("DownloadTypeID")!="1") ||
                (Value(info,"IsArchive")!=null && field("IsArchive")!="0") ||
                (Value(info,"IsFeaturePreview")!=null && field("IsFeaturePreview")!="0") ||
                (Value(info,"IsCRD")!=null && field("IsCRD")!="0")) return;
            DateTime stamp;
            if (Value(info,"ReleaseDateTime")!=null &&
                (!DateTime.TryParseExact(WebUtility.UrlDecode(field("ReleaseDateTime")),"ddd MMM d, yyyy",
                    CultureInfo.InvariantCulture,DateTimeStyles.AllowWhiteSpaces,out stamp) ||
                 stamp.ToString("dd.MM.yyyy",CultureInfo.InvariantCulture)!=item.Date)) return;
            var platforms=Value(info,"OSList") as object[];
            if (Value(info,"OSList")!=null && (platforms==null ||
                !platforms.Any(s=>sameOs(Value(s,"OSName") as string ?? "")))) return;
            var seriesList = Value(info,"series") as object[];
            if (seriesList == null || !seriesList.Where(s=>Value(s,"seriesname")==null ||
                sameFamily(WebUtility.UrlDecode(Value(s,"seriesname") as string ?? "")))
                .SelectMany(s => Value(s,"products") as object[] ?? new object[0])
                .Any(p => NvName(WebUtility.UrlDecode(Value(p,"productName") as string ?? "")) == NvName(d.Name))) return;
            string version = Regex.Escape(item.Version);
            string expected = @"^https://us\.download\.nvidia\.com/Windows/" + version + "/" + version +
                (notebook ? "-notebook" : "-desktop") + @"-win10-win11-64bit-international-dch-whql\.exe\z";
            if (!Find(field("DownloadURL"),expected).Success) return;
            item.DownloadUrl = field("DownloadURL");
            item.DownloadBytes = Estimate(field("DownloadURLFileSize"));
            item.Kind = "nvidia-exe";
        }

        static object Value(object json, string key)
        {
            var dict = json as IDictionary<string,object>;
            object value;
            return dict != null && dict.TryGetValue(key,out value) ? value : null;
        }

        static void Realtek(VendorResult item, Device d, int os, Func<string,string> read)
        {
            string ids = String.Join("\n",d.HardwareIds);
            var usb = Find(ids,@"\bUSB\\VID_0BDA&PID_(8152|8153|8155|8156|8157|815A)\b");
            var pci = Find(ids,@"\bPCI\\VEN_10EC&DEV_(8125|8126|8168|8169|8136|8127)\b");
            if (!usb.Success && !pci.Success) return;
            string model = "RTL" + (usb.Success ? usb : pci).Groups[1].Value.ToUpperInvariant();
            item.Url = "https://www.realtek.com/Download/List?cate_id=" + (usb.Success ? "585" : "584");
            string html = read(item.Url);
            if (!Find(html, @"\b" + model + @"[A-Za-z]*\b").Success) return;
            string title = os == 11 ? @"Win11(?: and Windows server 2025)? Auto Installation Program \(NetAdapterCx\)" :
                @"Win10(?:/Win11| and Windows server 2022)? Auto Installation Program \(NDIS\)";
            var m = Newest(html, @"<td>\s*" + title + @"\s*</td>\s*<td>([\dX.]{3,30})</td>\s*<td>(\d{4}/\d\d/\d\d)</td>",1,2);
            if (!m.Success) return;
            SetPackage(item,"Realtek " + model + " · " + (usb.Success ? "USB Ethernet" : "PCIe Ethernet"),
                m.Groups[1].Value,m.Groups[2].Value,d.Name + " · Windows " + os + ". " + Different);
            // This link leads to an interactive terms page, not an installer.
            int row = html.LastIndexOf("<tr",m.Index,StringComparison.OrdinalIgnoreCase);
            if (row < 0 || m.Index - row > 2200) return;
            var link = Find(WebUtility.HtmlDecode(html.Substring(row,m.Index-row)),
                @"href=""(/Download/ToDownload\?mode=first&type=direct&downloadid=[0-9]{1,9})""");
            if (!link.Success) return;
            item.Url = "https://www.realtek.com" + link.Groups[1].Value;
            item.Detail += " Realtek требует принять условия загрузки на сайте.";
        }

        static void Intel(VendorResult item, Device d, int os, Func<string,string> read)
        {
            string type = d.ClassName.ToUpperInvariant();
            string page = "", name = "";
            if (type == "NET" && Find(d.Name,@"\bWi-?Fi\b|Wireless-(?:AC|N)").Success)
            {
                page = "19351/intel-wireless-wi-fi-drivers-for-windows-10-and-windows-11.html";
                name = "Intel Wireless Wi-Fi";
            }
            else if (type == "NET" && Find(d.Name,@"\bEthernet\b|\bI2[12][0-9]\b").Success)
            {
                page = os == 11 ? "727998/intel-network-adapter-driver-for-microsoft-windows-11.html" :
                    "18293/intel-network-adapter-driver-for-windows-10.html";
                name = "Intel Ethernet";
            }
            else if (type == "BLUETOOTH" && Find(d.Name,@"Intel.*Bluetooth").Success)
            {
                page = "18649/intel-wireless-bluetooth-for-windows-10-and-windows-11.html";
                name = "Intel Wireless Bluetooth";
            }
            else if (type == "DISPLAY" && Find(d.Name,@"\bArc\b").Success)
            {
                page = "785597/intel-arc-graphics-windows.html";
                name = "Intel Arc Graphics";
            }
            else if (type == "DISPLAY" && Find(d.Name,@"Iris\b.*\bXe\b|\bUHD Graphics 7\d\d\b").Success)
            {
                page = "864990/intel-11th-14th-gen-processor-graphics.html";
                name = "Intel Graphics 11–14 поколений";
            }
            else if (type == "DISPLAY" && Find(d.Name,@"\b(?:UHD|HD) Graphics 6[23]0\b").Success)
            {
                page = "776137/intel-7th-10th-gen-processor-graphics-windows.html";
                name = "Intel Graphics 7–10 поколений";
            }
            if (page == "") return;
            item.Url = IntelRoot + page;
            string html = read(item.Url);
            string plain = Regex.Replace(WebUtility.HtmlDecode(html), @"<[^>]{1,2000}>", " ", RegexOptions.None,MatchLimit);
            plain = Regex.Replace(plain,@"\s+"," ",RegexOptions.None,MatchLimit);
            var pkg = Newest(plain,@"\bVersion\s*:?\s*(\d+(?:\.\d+){1,4})\s*(?:WHQL Certified )?([A-Za-z]+ \d{1,2}, \d{4}|[0-9]{1,2}/[0-9]{1,2}/\d{4})\s+ID\s*#?" + page.Split('/')[0] + @"\b",1,2);
            if (pkg.Success)
                SetPackage(item, name + " · " + d.Name, pkg.Groups[1].Value, pkg.Groups[2].Value,
                    "Общий пакет для семейства устройств. Сверьте точную модель в списке поддержки. " + Different);
        }

        internal static VendorResult Lookup(ComputerSnapshot pc, Device d, int os, Func<string,string> read)
        {
            string brand;
            string url = Support.ForDevice(d.Provider,d.Manufacturer,out brand);
            var item = new VendorResult { Brand=brand, Current=d.Version, Category=d.Category, Url=url, DeviceId=d.Id,
                Title=d.Name, Status="Сверьте модель", Detail="Точный пакет не определён. Проверьте модель в официальном каталоге." };
            if (os != 10 && os != 11)
            {
                item.Detail = "Для этой версии Windows нужна ручная проверка в каталоге.";
                return item;
            }
            try
            {
                if (brand == "AMD" && d.ClassName.Equals("Display",StringComparison.OrdinalIgnoreCase)) Amd(item,d,pc,os,read);
                else if (brand == "NVIDIA" && d.ClassName.Equals("Display",StringComparison.OrdinalIgnoreCase)) Nvidia(item,d,os,read);
                else if (brand == "Realtek" && d.ClassName.Equals("Net",StringComparison.OrdinalIgnoreCase)) Realtek(item,d,os,read);
                else if (brand == "Intel") Intel(item,d,os,read);
            }
            catch (Exception ex)
            {
                if (!(ex is WebException || ex is IOException || ex is InvalidDataException || ex is XmlException ||
                    ex is RegexMatchTimeoutException || ex is System.Security.Authentication.AuthenticationException)) throw;
                var web = ex as WebException;
                var response = web == null ? null : web.Response as HttpWebResponse;
                string status = response == null ? "" : " (HTTP " + (int)response.StatusCode + ")";
                if (response != null) response.Dispose();
                if (item.Package)
                {
                    item.Detail += " Дополнительные сведения о выпуске недоступны" + status + ".";
                    return item;
                }
                item.Status = "Каталог недоступен";
                item.Detail = "Не удалось получить сведения с сайта " + brand + status + ". Откройте страницу в браузере.";
            }
            return item;
        }

        public static void Search(ComputerSnapshot pc, List<VendorResult> results)
        {
            // Legacy csc builds can default to SSL 3 and TLS 1.0.
            if (ServicePointManager.SecurityProtocol == (SecurityProtocolType.Ssl3 | SecurityProtocolType.Tls))
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            int os = pc.OS.Contains("Windows 11") ? 11 : pc.OS.Contains("Windows 10") ? 10 : 0;
            if (!Environment.Is64BitOperatingSystem ||
                String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"),"ARM64",StringComparison.OrdinalIgnoreCase))
                os = 0;
            var devices = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            var other = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            var brands = new HashSet<string>();
            foreach (var d in pc.Devices)
            {
                string brand;
                if (Support.ForDevice(d.Provider,d.Manufacturer,out brand) == null) continue;
                string type = d.ClassName.ToUpperInvariant();
                if (type == "DISPLAY" && brand != "Realtek" || type == "NET" && (brand == "Intel" || brand == "Realtek") ||
                    type == "BLUETOOTH" && brand == "Intel" && Find(d.Name,"Intel.*Bluetooth").Success)
                {
                    devices[brand + "|" + type + "|" + d.Name] = d;
                    brands.Add(brand);
                }
                else if (!other.ContainsKey(brand)) other[brand] = d;
            }
            foreach (var pair in other.Where(p => !brands.Contains(p.Key))) devices[pair.Key] = pair.Value;
            var found = devices.Values.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(d => Lookup(pc,d,os,ReadPage)).ToList();
            results.AddRange(found);
        }
    }
}
