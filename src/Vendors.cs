using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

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

    internal sealed partial class Dashboard
    {
        List<VendorResult> vendors = new List<VendorResult>();
        readonly ScanQuery<List<VendorResult>> computerCatalog=new ScanQuery<List<VendorResult>>();
        readonly ScanQuery<List<VendorResult>> componentCatalog=new ScanQuery<List<VendorResult>>();
        bool VendorsOpen { get { return Get<RadioButton>("VendorsTab").IsChecked == true; } }
        int PackageCount { get { return vendors.Count(v => v.Package); } }
        bool CatalogUnavailable { get { return vendors.Any(v=>v.Status=="Каталог недоступен"); } }
        internal static List<VendorResult> Collect(ComputerSnapshot snapshot, bool component)
        {
            var list = new List<VendorResult>();
            string brand;
            string url = Support.ForComputer(snapshot.Model,out brand);
            try
            {
                if (component) ChipCatalog.Search(snapshot,list);
                else if (brand == "HONOR") HonorCatalog.Search(snapshot,list);
                else if (url != null) LaptopCatalog.Search(snapshot,list);
            }
            catch (Exception)
            {
                list.Add(new VendorResult { Brand=component ? "Компоненты" : brand, Title="Не удалось проверить каталог",
                    Status="Каталог недоступен", Url=component ? "" : url, Detail="Сайт не ответил или изменил формат сведений о пакетах." });
            }
            return list;
        }

        void PrepareCatalogs(bool searching)
        {
            vendors.Clear();
            Get<ItemsControl>("VendorCards").ItemsSource = null;
            Get<RadioButton>("VendorsTab").Tag = searching ? "…" : "–";
            Text("VendorInfo").Text = searching ? "Проверяем официальные каталоги…" : "Нажмите «Найти обновления», чтобы проверить официальные сайты производителей.";
        }

        // A stalled source must not discard a successful Windows Update response
        // or prevent refreshing the other catalog. Only completed results reach WPF.
        async Task<List<VendorResult>> SearchSource(ComputerSnapshot snapshot,bool component)
        {
            var query=component ? componentCatalog : computerCatalog;
            string name=component ? "Каталог компонентов" : "Каталог компьютера";
            try
            {
                return await query.Run(()=>Collect(snapshot,component),TimeSpan.FromMinutes(20),name);
            }
            catch(Exception ex)
            {
                return new List<VendorResult>{new VendorResult {Title=name,Status="Каталог недоступен",
                    Detail=ex is TimeoutException || ex is InvalidOperationException ? ex.Message : "Повторите поиск позже."}};
            }
        }

        async Task SearchCatalogs(ComputerSnapshot snapshot)
        {
            var groups = await Task.WhenAll(SearchSource(snapshot,false), SearchSource(snapshot,true));
            vendors = groups.SelectMany(group=>group).OrderByDescending(v=>v.Direct).ThenByDescending(v=>v.Package).ToList();
            Get<ItemsControl>("VendorCards").ItemsSource = vendors;
            Get<RadioButton>("VendorsTab").Tag = CatalogUnavailable ? "!" : PackageCount.ToString();
            Text("VendorInfo").Text = CatalogUnavailable ? "Не все каталоги ответили. Проверьте сообщения ниже и повторите поиск позже."
                : vendors.Count == 0 ? "Для этого оборудования нет поддерживаемых каталогов. См. также вкладку «Обновления»."
                : "В «Обновить всё» входят совместимые пакеты с подтверждёнными версиями. Комплекты для развёртывания можно скачать отдельно. Прошивки и совпадения по неполной модели требуют ручной проверки.";
            Get<ScrollViewer>("Vendors").ScrollToHome();
        }

        void VendorClick(object sender,RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            var item = button == null ? null : button.Tag as VendorResult;
            if (item == null || busy || !button.IsEnabled || !button.IsVisible || !vendors.Contains(item)) return;
            if ((string)button.CommandParameter == "download") { DownloadOnly(item); return; }
            if ((string)button.CommandParameter == "install") { PlanUpdates(item); return; }
            if (button.CommandParameter == null)
            {
                if (item.HasLink) Program.Open(Window,item.Link);
                return;
            }
            var row = rows.FirstOrDefault(r=>!r.Offline && r.Item.Id == item.DeviceId);
            if (row != null && (string)button.CommandParameter == "prepare") PrepareAndOpen(row.Item, item);
            else if (row != null) ShowDevice(row);
            else MessageBox.Show(Window,"Сверьте модификацию компьютера на сайте производителя. Если пакет содержит распакованный INF, откройте нужное устройство и выберите «Установить из INF».\n\nПеред запуском установщика вне driv нажмите «Резервные копии» → «Сохранить все».",
                "Установка с сайта производителя",MessageBoxButton.OK,MessageBoxImage.Information);
        }

        async void PrepareAndOpen(Device device, VendorResult item)
        {
            if (busy || !item.HasLink || !vendors.Contains(item)) return;
            installing=true;
            SetBusy(true,"Сохраняем резервную копию",device.Name);
            try
            {
                await Task.Run(() =>
                {
                    var current = Inventory.Read().Devices.FirstOrDefault(d=>d.Id == device.Id);
                    if (current == null || current.Version != device.Version || current.Inf != device.Inf)
                        throw new InvalidOperationException("Устройство или версия изменились. Повторите поиск.");
                    BackupStore.Verify(BackupStore.Save(current));
                });
                if (!Window.IsVisible) return;
                Text("Footer").Text = "Копия сохранена и проверена    ·    " + device.Name + "    ·    " + device.Version;
                Program.Open(Window,item.Link);
            }
            catch(Exception ex)
            {
                if (Window.IsVisible) MessageBox.Show(Window,ex.Message,"Не удалось подготовить копию",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally { installing=false; UpdateStatus(); }
        }
    }
}
