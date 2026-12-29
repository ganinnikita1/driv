using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Cache;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;

namespace DriverScope
{
    // Synthetic responses only. No GetResponse, device scan, CAB extraction or installers.
    internal static class CatalogFreshnessChecks
    {
        static int passed;
        static void Check(bool state,string message)
        {
            if (!state) throw new Exception("FAIL catalog: " + message);
            ++passed;
        }

        internal static ComputerSnapshot Computer(string model, params Device[] devices)
        {
            return new ComputerSnapshot { Model=model, OS="Windows 11 • 24H2", Cpu="Intel", RamGB=16,
                Devices=devices.ToList(), Disconnected=new List<Device>() };
        }

        internal static Device Device(string brand,string name,string pci,string type="Display")
        {
            string id=@"PCI\VEN_"+pci;
            return new Device { Name=name, Provider=brand, Manufacturer=brand, ClassName=type, Category=type,
                Id=id+@"\DEMO", HardwareIds=new[]{id}, CompatibleIds=new string[0], Version="32.0.15.6094",
                Inf="oem1.inf", Signed=true, Date="01.03.2025" };
        }

        internal static string AmdCard(string version,string date,string quality="WHQL")
        {
            return "<h4>AMD Software: Adrenalin Edition</h4><p>Adrenalin "+version+" "+quality+"</p>"+
                "Release Date</strong><p>"+date+"</p><a href=\"https://drivers.amd.com/drivers/whql-amd-software-adrenalin-edition-"+
                version+"-win11-a.exe\" aria-label=\"Download AMD Software: Adrenalin Edition\">Download</a>"+
                "<a href=\"/en/resources/support-articles/release-notes/RN-RAD-WIN-"+version.Replace('.','-')+".html\">Notes</a>";
        }

        static void Amd()
        {
            var d=Device("AMD","AMD Radeon RX 7600","1002&DEV_1234");
            var pc=Computer("Demo",d);
            const string page="<h1>AMD Radeon RX 7600 Drivers and Downloads</h1>Windows 11 - 64-Bit Edition";
            string html=page+AmdCard("26.9.1","2026-09-10");
            string model="7600";
            Func<string,string> read=url=>{
                if (url.Contains("drivers.html/")) return html;
                bool old=url.EndsWith("26-9-1.html");
                string release=old?"26.9.1":"26.10.1";
                return "<h1>AMD Software: Adrenalin Edition "+release+"</h1><td>AMD Radeon RX "+model+"</td>"+
                    "<li>AMD Software: Adrenalin Edition "+release+" Driver Version for Windows 11 Windows Driver Store Version "+
                    (old?"32.0.100.1":"32.0.101.2")+"</li>";
            };
            var oldResult=ChipCatalog.Lookup(pc,d,11,read);
            Check(oldResult.Version=="26.9.1" && new BatchEntry(pc,oldResult).Available,"AMD initial offer");
            html+=AmdCard("26.10.1","2026-10-10")+AmdCard("27.1.1","2027-01-08","Preview")+
                "<button class=\"accordion-button\">Windows 10 - 64-Bit Edition</button>"+AmdCard("28.1.1","2028-01-01");
            var latest=ChipCatalog.Lookup(pc,d,11,read);
            Check(latest.Version=="26.10.1" && latest.NativeVersion=="32.0.101.2" &&
                latest.DownloadUrl.Contains("-26.10.1-win11-") && new BatchEntry(pc,latest).Available,
                "AMD newest WHQL in the correct OS panel, matching native version and installer");
            Check(new BatchEntry(pc,latest).Id!=new BatchEntry(pc,oldResult).Id,"AMD selection invalidated on recheck");
            model="7800";
            Check(!new BatchEntry(pc,ChipCatalog.Lookup(pc,d,11,read)).Available,"wrong AMD model in notes");
            Check(!ChipCatalog.Lookup(pc,d,11,url=>{throw new WebException();}).Package,"failure cannot reuse a stale package");
        }

        internal static string NvRow(string id,string version,string date)
        {
            return "<a href=\"https://www.nvidia.com/download/driverResults.aspx/"+id+
                "/en-us\">GeForce Game Ready Driver</a><sup>WHQL</sup><td>"+version+"</td><td>"+date+"</td>";
        }

        static void Nvidia()
        {
            var d=Device("NVIDIA","NVIDIA GeForce RTX 4060","10DE&DEV_1234");
            var pc=Computer("Demo",d);
            var html=NvRow("123","610.01","December 29, 2025")+NvRow("124","620.02","January 4, 2026");
            string id="124",version="620.02";
            Func<string,string> read=url=>{
                if (url.Contains("lookupValueSearch")) return "<LookupValueSearch><LookupValues><LookupValue><Name>"+
                    (url.Contains("TypeID=2")?"GeForce RTX 40 Series":d.Name)+
                    "</Name><Value>1</Value></LookupValue></LookupValues></LookupValueSearch>";
                if (url.Contains("processFind")) return html;
                var info=new { ID=id, Version=version, DetailsURL="https://www.nvidia.com/en-us/drivers/details/"+id+"/",
                    IsWHQL="1",IsBeta="0",HasNetInst="0",IsActive="1",IsEmailRequired="0",Is64Bit="1",IsDC="1",
                    Name="GeForce Game Ready Driver",OSName="Windows 11",
                    series=new[]{new {products=new[]{new {productName=d.Name}}}},
                    DownloadURL="https://us.download.nvidia.com/Windows/"+version+"/"+version+"-desktop-win10-win11-64bit-international-dch-whql.exe" };
                return new JavaScriptSerializer().Serialize(new {Success="1",IDS=new[]{new {downloadInfo=info}}});
            };
            var current=ChipCatalog.Lookup(pc,d,11,read);
            Check(current.Version=="620.02" && current.Direct && new BatchEntry(pc,current).Available,
                "NVIDIA newest WHQL despite first older row");
            html+=NvRow("125","630.10","January 5, 2026");
            Check(!ChipCatalog.Lookup(pc,d,11,read).Direct,"NVIDIA stale JSON does not authorize new HTML offer");
            id="125"; version="630.10";
            var updated=ChipCatalog.Lookup(pc,d,11,read);
            Check(updated.Version==version && updated.Direct && updated.DownloadUrl!=current.DownloadUrl,
                "NVIDIA refreshed URL after both sources agree");
        }

        static void AmdBoundaries()
        {
            var d=Device("AMD","AMD Radeon RX 7600","1002&DEV_1234");
            var pc=Computer("Demo",d);
            const string page="<h1>AMD Radeon RX 7600 Drivers and Downloads</h1>Windows 11 - 64-Bit Edition";
            const string notes="<h1>AMD Software: Adrenalin Edition 26.10.1</h1><td>AMD Radeon RX 7600</td>"+
                "<li>AMD Software: Adrenalin Edition 26.10.1 Driver Version for Windows 11 Windows Driver Store Version 32.0.101.2</li>";
            string card=AmdCard("26.10.1","2026-10-10");
            int cut=card.IndexOf("<a href=",StringComparison.Ordinal);
            string details=card.Substring(0,cut), links=card.Substring(cut);
            Func<string,string,VendorResult> lookup=(body,release)=>ChipCatalog.Lookup(pc,d,11,
                url=>url.Contains("drivers.html/")?page+body:release);
            Check(lookup("<article>"+card+"</article>",notes).Direct,"AMD article with correct EXE");
            foreach (string divide in new[]{"</article>","<article class='next'>","<h4 class='other'>Another package</h4>"})
            {
                Check(!lookup(details+divide+links,notes).Direct,"AMD adjacent link "+divide);
                Check(!lookup(card.Replace("Release Date",divide+"Release Date"),notes).Direct,"AMD adjacent date "+divide);
            }
            Check(!lookup("Windows 10 - 64-Bit Edition"+card.Replace("-win11-","-win10-win11-"),notes).Direct,
                "AMD shared installer on a different Windows panel");
            Check(!lookup(card+links.Replace("-a.exe","-b.exe"),notes).Direct,"AMD conflicting installers");
            Check(!lookup(card+links.Replace("26-10-1.html","26-10-1-polaris-vega.html"),notes).Direct,"AMD conflicting notes");
            Check(lookup(card+links,notes).Direct,"AMD repeated identical link");
            foreach (string model in new[]{"7600M","7600S"})
                Check(!lookup(card,notes.Replace("7600",model)).Direct,"AMD desktop with mobile-only notes "+model);
            Check(!lookup(card,notes.Replace("Windows 11","Windows 10")).Direct,"AMD notes for another OS");
            Check(!lookup(card.Replace("2026-10-10","2026-02-30"),notes).Direct,"AMD invalid date");
            var integrated=Device("AMD","AMD Radeon 780M Graphics","1002&DEV_15BF");
            var laptop=Computer("Demo",integrated);
            laptop.Cpu="AMD Ryzen 7 8845HS";
            string cpu="<h1>AMD Ryzen 7 8845HS Drivers and Downloads</h1><dt>Graphics Model</dt><dd>AMD Radeon 780M</dd>"+
                "<dt>Other</dt><dd>780M</dd>Windows 11 - 64-Bit Edition"+card;
            Func<string,bool> identified=html=>ChipCatalog.Lookup(laptop,integrated,11,url=>url.Contains("drivers.html/")?html:
                notes.Replace("AMD Radeon RX 7600","AMD Ryzen Processors with Radeon Graphics")).Direct;
            Check(identified(cpu) && !identified(cpu.Replace("Radeon 780M","Radeon 760M")),
                "AMD graphics model cannot come from an adjacent specification");
        }

        static void NvidiaBoundaries()
        {
            var d=Device("NVIDIA","NVIDIA GeForce RTX 4060 Laptop GPU","10DE&DEV_28E0");
            var pc=Computer("Demo",d);
            Func<string,string,string,string> xml=(parent,name,id)=>"<LookupValueSearch><LookupValues><LookupValue ParentID='"+
                parent+"'><Name>"+name+"</Name><Value>"+id+"</Value></LookupValue></LookupValues></LookupValueSearch>";
            const string family="GeForce RTX 40 Series (Notebooks)";
            var info=new {Success="1",ID="124",Version="620.02",DetailsURL="https://www.nvidia.com/en-us/drivers/details/124/",
                IsWHQL="1",IsBeta="0",HasNetInst="0",IsActive="1",IsEmailRequired="0",Is64Bit="1",IsDC="1",
                IsFeaturePreview="0",IsArchive="0",IsCRD="0",DownloadTypeID="1",ReleaseDateTime="Sun Jan 04, 2026",
                Name="GeForce Game Ready Driver",OSName="Windows%2011",OSList=new[]{new {OSName="Windows 11"}},
                series=new[]{new {seriesname=family,products=new[]{new {productName=d.Name}}}},
                DownloadURL="https://us.download.nvidia.com/Windows/620.02/620.02-notebook-win10-win11-64bit-international-dch-whql.exe"};
            string[] replies={xml("1",family,"129"),xml("129",d.Name,"1007"),NvRow("124","620.02","January 4, 2026"),
                new JavaScriptSerializer().Serialize(new {Success="1",IDS=new[]{new {downloadInfo=info}}})};
            Func<int,string,bool> lookup=(stage,changed)=>{
                int n=0;
                var result=ChipCatalog.Lookup(pc,d,11,url=>{int i=n++;return i==stage?changed:replies[i];});
                return result.Direct && new BatchEntry(pc,result).Available;
            };
            Check(lookup(-1,null),"NVIDIA four matching responses");
            Check(!lookup(0,xml("2",family,"129")) && !lookup(1,xml("127",d.Name,"1007")),
                "NVIDIA late XML for another product or family");
            foreach (string next in new[]{"</tr><tr>","<td>Wrong cell</td>","<a href='other'>Other</a>"})
                Check(!lookup(2,replies[2].Replace("</sup>","</sup>"+next)),"NVIDIA split HTML row "+next);
            foreach (var pair in new Dictionary<string,string> {
                {family,"GeForce RTX 50 Series (Notebooks)"},{"Windows%2011","Windows%2011%20ARM64"},
                {"Windows 11","Windows 10 64-bit"},{"Sun Jan 04, 2026","Sat Jan 03, 2026"},
                {"\"IsArchive\":\"0\"","\"IsArchive\":\"1\""},{"\"IsFeaturePreview\":\"0\"","\"IsFeaturePreview\":\"1\""},
                {"\"IsCRD\":\"0\"","\"IsCRD\":\"1\""},{"\"DownloadTypeID\":\"1\"","\"DownloadTypeID\":\"2\""},
                {"\"downloadInfo\":{\"Success\":\"1\"","\"downloadInfo\":{\"Success\":\"0\""}})
                Check(!lookup(3,replies[3].Replace(pair.Key,pair.Value)),"NVIDIA conflicting JSON "+pair.Key);
        }

        static void Components()
        {
            var wifi=Device("Intel","Intel Wi-Fi 6","8086&DEV_0001","Net");
            var pc=Computer("Demo",wifi);
            string page="Version: 23.9.0 1/2/2026 ID #19351";
            var initial=ChipCatalog.Lookup(pc,wifi,11,url=>page);
            Check(initial.Version=="23.9.0" && !initial.Direct,"Intel family page is advisory");
            page+=" Version: 23.10.0 1/2/2026 ID #19351 Version: 99.0.0 1/2/2027 ID #19352";
            Check(ChipCatalog.Lookup(pc,wifi,11,url=>page).Version=="23.10.0","Intel numeric tie-break and exact family ID");
            Check(!ChipCatalog.Lookup(pc,wifi,0,url=>{throw new Exception("unexpected fetch");}).Package,"unsupported OS stays manual");
            var lan=Device("Realtek","Realtek PCIe","10EC&DEV_8168","Net");
            const string title="<td>Win11 Auto Installation Program (NetAdapterCx)</td>";
            string table="RTL8168 <tr>"+title+"<td>11.1</td><td>2025/12/31</td></tr>"+
                "<tr><a href=\"/Download/ToDownload?mode=first&amp;type=direct&amp;downloadid=123\">Info</a>"+
                title+"<td>11.2</td><td>2026/01/01</td></tr>";
            var result=ChipCatalog.Lookup(Computer("Demo",lan),lan,11,url=>table);
            Check(result.Version=="11.2" && result.Url.EndsWith("downloadid=123") && !result.Direct,
                "Realtek latest record keeps its own terms link");
        }

        static void Laptops()
        {
            var pc=Computer("LENOVO 1234AB");
            Func<string,string,string,string> pack=(release,date,name)=>"<SCCM os=\"win11\" version=\""+release+
                "\" date=\""+date+"\" crc=\""+new string('b',64)+"\">https://download.lenovo.com/pccbbs/demo/"+name+".exe</SCCM>";
            string xml="<Catalog><Model name=\"Demo\" arch=\"Intel\"><Type>1234</Type>"+
                pack("24H2","12/10/2025","old")+pack("24H2","01/02/2026","new")+pack("*","12/10/2027","generic")+
                pack("25H2","12/10/2028","other")+"</Model></Catalog>";
            var model=LaptopCatalog.Match(pc,"Lenovo","x64",Encoding.UTF8.GetBytes(xml));
            Check(model.Version=="new.exe" && model.Direct && model.Date=="02.01.2026","Lenovo exact OS before wildcard, chronological dates");
            Check(LaptopCatalog.Match(pc,"Lenovo","ARM64",Encoding.UTF8.GetBytes(xml))==null,"Lenovo unsupported architecture");
            string nested="<Catalog><Model name='Demo'><Type>1234</Type><Model name='Wrong'><Type>9999</Type>"+
                pack("24H2","01/02/2026","other")+"</Model></Model></Catalog>";
            Check(LaptopCatalog.Match(pc,"Lenovo","x64",Encoding.UTF8.GetBytes(nested))==null,
                "Lenovo nested file belongs to a different model");
            pc=Computer("HP Demo");
            Func<string,string,string> hp=(code,date)=>"<a href=\"https://ftp.hp.com/pub/softpaq/sp100-200/"+code+".html\">Info</a>"+
                "<a href=\"https://ftp.hp.com/pub/softpaq/sp100-200/"+code+".exe\" title=\"Version: 1.0 Release Date: "+date+"\">"+code+".exe</a>";
            xml="<div id=\"tableDiv\"><table><tr><th>PC</th><th>Windows 11 64-bit, 24H2</th><th>Windows 11 64-bit, 25H2</th></tr>"+
                "<tr><td><p>HP Demo</p></td><td>"+hp("sp101","12/20/2025")+hp("sp102","01/03/2026")+
                "</td><td>"+hp("sp103","01/03/2027")+"</td></tr></table></div>";
            var latest=LaptopCatalog.Match(pc,"HP","x64",Encoding.UTF8.GetBytes(xml));
            Check(latest.DownloadUrl.EndsWith("sp102.exe") && latest.Date=="03.01.2026","HP latest SoftPaq in matching column");
            Check(LaptopCatalog.Match(pc,"HP","x64",Encoding.UTF8.GetBytes(xml.Replace("25H2","24H2")))==null,
                "HP conflicting columns for the same OS");
            xml=xml.Replace("sp102.exe\" title","sp999.exe\" title");
            Check(LaptopCatalog.Match(pc,"HP","x64",Encoding.UTF8.GetBytes(xml)).DownloadUrl.EndsWith("sp101.exe"),
                "HP mismatched EXE cannot supply date or URL");
            Func<string,string,string,string> dell=(id,date,arch)=>"<DriverPackage type=\"win\" releaseID=\""+id+
                "\" dateTime=\""+date+"\"><OperatingSystem osCode=\"Windows11\" osArch=\""+arch+"\"/><Model name=\"Demo\"/></DriverPackage>";
            var doc=new XmlDocument { XmlResolver=null };
            doc.LoadXml("<Catalog>"+dell("AAAAA","not-a-date","x64")+dell("BBBBB","2026-01-01T10:42:00","x64")+
                dell("CCCCC","2027-01-01T10:42:00","ARM64")+"</Catalog>");
            var chosen=LaptopCatalog.Dell(doc,"Dell Demo","11","x64");
            Check(chosen.Url.EndsWith("BBBBB") && !chosen.Direct,"Dell valid same-architecture package only");
            string digest="<Hash algorithm='SHA256'>"+new string('b',64)+"</Hash>";
            string direct="<Catalog><DriverPackage type='win' releaseID='ABCDE' dateTime='2026-11-01' format='exe' "+
                "path='FOLDER123/1/test_ABCDE.exe'><Cryptography>"+digest+"</Cryptography>"+
                "<OperatingSystem osCode='Windows11' osArch='x64'/><Model name='Demo'/></DriverPackage></Catalog>";
            Func<string,VendorResult> find=body=>{doc.LoadXml(body);return LaptopCatalog.Dell(doc,"Dell Demo","11","x64");};
            Check(find(direct).Direct,"Dell matching release token and checksum");
            Check(!find(direct.Replace("test_ABCDE","test_ABCDEF")).Direct,"Dell other release with common prefix");
            Check(!find(direct.Replace(digest,digest+digest.Replace('b','a'))).Direct,"Dell conflicting package hashes");
            Check(find(direct.Replace("<Model name='Demo'/>","<DriverPackage><Model name='Demo'/></DriverPackage>"))==null,
                "Dell separate packages cannot share model and OS");
        }

        static void Honor()
        {
            var pc=Computer("HONOR ABC-1",Device("Intel","Intel Wi-Fi 6","8086&DEV_0001","Net"));
            string models="{\"responseCode\":\"200\",\"responseData\":{\"productList\":[{\"offeringCode\":\"OFFE123456\",\"displayName\":\"Demo ABC-1\"}]}}";
            string items="callback({\"responseCode\":\"200\",\"responseData\":{\"detailList\":["+
                "{\"attachmentName\":\"WLAN_1.zip\",\"versionNumber\":\"1.0\",\"updateTime\":\"2025/12/1 12:00:00\"},"+
                "{\"attachmentName\":\"WLAN_2.zip\",\"versionNumber\":\"2.0\",\"updateTime\":\"2026/1/1 12:00:00\"},"+
                "{\"attachmentName\":\"BIOS_3.zip\",\"versionNumber\":\"3.0\",\"updateTime\":\"2027/1/1 12:00:00\"}]}});";
            var results=new List<VendorResult>();
            HonorCatalog.Search(pc,results,path=>path.StartsWith("ccpc/")?models:items);
            Check(results.Count==2 && results[0].Version=="2.0" && results.All(i=>!i.Direct),
                "HONOR preserves variants newest first and excludes BIOS");
            results.Clear();
            HonorCatalog.Search(pc,results,path=>path.StartsWith("ccpc/")?models:items.Replace("2.0","2.1"));
            Check(results[0].Version=="2.1","HONOR refreshed response");
            results.Clear();
            HonorCatalog.Search(pc,results,path=>path.StartsWith("ccpc/")?models:items.Replace("WLAN_1","Driver_BIOS_1")
                .Replace("WLAN_2","PC_Manager_2"));
            Check(!results.Any(i=>i.Package),"HONOR excludes underscore-delimited BIOS and PC Manager");
        }

        internal static int Run()
        {
            passed=0;
            var request=CatalogData.Request("https://www.intel.com/");
            Check(request.CachePolicy.Level==RequestCacheLevel.NoCacheNoStore &&
                request.Headers[HttpRequestHeader.CacheControl].Contains("no-cache") &&
                request.Headers[HttpRequestHeader.Pragma]=="no-cache","disable local and intermediary HTTP cache reuse");
            Amd();
            Nvidia();
            AmdBoundaries();
            NvidiaBoundaries();
            Components();
            Laptops();
            Honor();
            return passed;
        }
    }
}
