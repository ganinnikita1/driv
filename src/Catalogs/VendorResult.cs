using System;
using System.Linq;
using System.Windows;

namespace DriverScope
{
    internal sealed class VendorResult
    {
        public string Brand="", Title="", Version="", Date="", Url="", Detail="", Status="", Category="", Current="", DeviceId="";
        public string DownloadUrl="", SHA256="", NativeVersion="", NativeFloor="", NativeChoices="", Kind="";
        public long DownloadBytes=0;
        public bool Direct { get { return !String.IsNullOrEmpty(DownloadUrl) && PackageDownload.Allowed(Brand,DownloadUrl); } }
        public Visibility ShowDownload { get { return Direct ? Visibility.Visible : Visibility.Collapsed; } }
        public Visibility ShowInstall { get { return Direct && Kind != "oem-pack" ? Visibility.Visible : Visibility.Collapsed; } }
        public bool Package;
        public string Heading { get { return Join(Brand,Category,Status); } }
        public string Name { get { return Title; } }
        public string Note { get { return Detail; } }
        public string Numbers
        {
            get
            {
                return Join(String.IsNullOrEmpty(Version) ? "" : "Пакет " + Version,
                    Date, String.IsNullOrEmpty(Current) ? "" : "Драйвер в Windows " + Current);
            }
        }
        public string ActionName { get { return String.IsNullOrEmpty(DeviceId) ? "Как установить" : "К устройству"; } }
        static string Join(params string[] parts) { return String.Join("    ·    ",parts.Where(p=>!String.IsNullOrWhiteSpace(p))); }
        static readonly string[] Domains = { "www.amd.com","www.intel.com","www.nvidia.com","www.realtek.com","www.honor.com",
            "www.dell.com","support.lenovo.com","pcsupport.lenovo.com","ftp.hp.com","support.hp.com","www.asus.com","www.acer.com","www.msi.com" };
        public string Link
        {
            get
            {
                Uri uri;
                if (!Uri.TryCreate(Url,UriKind.Absolute,out uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
                    uri.UserInfo.Length != 0 || !Domains.Contains(uri.IdnHost,StringComparer.OrdinalIgnoreCase)) return null;
                return uri.AbsoluteUri;
            }
        }
        public bool HasLink { get { return Link != null; } }
        public Visibility CanPrepare { get { return !Direct && HasLink && !String.IsNullOrEmpty(DeviceId) && !String.IsNullOrWhiteSpace(Current) ? Visibility.Visible : Visibility.Collapsed; } }
    }
}
