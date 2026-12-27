using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DriverScope
{
    // Tests use sample data only. No driver service, system inventory or network.
    internal static class InterfaceChecks
    {
        static int passed;
        static void Check(bool state,string text)
        {
            if(!state) throw new Exception(text);
            passed++;
        }
        static void Render(FrameworkElement element,string name)
        {
            element.UpdateLayout();
            element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            int w = (int)element.ActualWidth, h = (int)element.ActualHeight;
            var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            target.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using(var output=File.Open(name+".png",FileMode.CreateNew)) encoder.Save(output);
            Console.WriteLine("{0} {1} x {2}",name,w,h);
        }
        static Device Sample(string name,string type,string cat,string vendor,string version,string date,int code=0)
        {
            return new Device {Name=name, ClassName=type, Category=cat, Manufacturer=vendor,Provider=vendor,
                Version=version,Date=date, Inf=version==""?"":"sample.inf", ErrorCode=code, Id="DEMO\\"+name,
                HardwareIds=new[]{"MOCK\\"+name},CompatibleIds=new string[0], Signed=code==0};
        }
        [STAThread] static int Main()
        {
            try {
                Program.Setup();
                var devices = new List<Device> {
                    Sample("NVIDIA GeForce RTX 4060 Laptop GPU","Display","Видеоадаптеры","NVIDIA","32.0.15.7283","18.03.2025"),
                    Sample("Intel® Wi-Fi 6E AX211 160MHz","Net","Сетевые адаптеры","Intel","23.110.0.5","28.01.2025"),
                    Sample("Realtek PCIe GbE Family Controller","Net","Сетевые адаптеры","Realtek","10.73.815.2024","15.08.2024"),
                    Sample("Samsung SSD 990 PRO 1TB","DiskDrive","Дисковые устройства","Microsoft","10.0.26100.1","21.06.2006"),
                    Sample("Realtek® Audio","Media","Звуковые устройства","Realtek","6.0.9757.1","22.10.2024"),
                    Sample("Intel® Wireless Bluetooth®","Bluetooth","Bluetooth","Intel","23.100.1.1","11.12.2024"),
                    Sample("HD Camera","Camera","Камеры","SunplusIT","5.0.18.11","18.10.2024"),
                    Sample("Встроенный дисплей","Monitor","Мониторы","Microsoft","10.0.26100.1","21.06.2006"),
                    Sample("Батарея с ACPI-совместимым управлением","Battery","Батареи","Microsoft","10.0.26100.1","21.06.2006"),
                    Sample("Стандартная клавиатура","Keyboard","Клавиатуры","Microsoft","10.0.26100.1","21.06.2006")
                };
                var pc = new ComputerSnapshot { Model="Lenovo Legion 5", OS="Windows 11  •  24H2", Cpu="Intel Core i7",
                    RamGB=16,Devices=devices,Disconnected=new List<Device>() };
                var board = new Dashboard();
                var win=board.Window;
                win.WindowStartupLocation=WindowStartupLocation.Manual;
                win.ShowActivated=false;win.ShowInTaskbar=false;win.Left=-16000;win.Top=-16000;
                win.Width=1196;win.Height=834;
                board.Display(pc,null); win.Show();
                var root=(FrameworkElement)win.Content;
                var list=(ListBox)win.FindName("Rows");
                var search=(TextBox)win.FindName("SearchBox");
                var all=(Button)win.FindName("UpdateAll");
                var refresh=(Button)win.FindName("Refresh");
                var title=(TextBlock)win.FindName("TitleText");
                Render(root,"devices");
                Check(list.Items.Count==10 && all.IsEnabled && refresh.IsEnabled,"dashboard");
                Check(list.ItemContainerGenerator.ContainerFromIndex(0)!=null,"row visible");
                foreach (int width in new[]{1196,1044,1000,790})
                {
                    win.Width=width;win.Height=width>=1000?710:540;
                    win.UpdateLayout();
                    Check(search.IsVisible && search.ActualWidth>80,"search visible");
                    Check(all.ActualHeight>=36 && list.ActualHeight>90,"action and list");
                    Check(((ColumnDefinition)((Grid)root).ColumnDefinitions[0]).ActualWidth==(width<1040?82:228),"sidebar width");
                    search.Text="23.110";
                    Check(list.Items.Count==1,"version filter");
                    search.Text="does not exist";
                    Check(list.Items.Count==0 && ((TextBlock)win.FindName("NoRows")).IsVisible,"empty state");
                    ((Button)win.FindName("Clear")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(list.Items.Count==10 && search.Text=="","clear filter");
                    foreach (string tab in new[]{"UpdatesTab","VendorsTab","DevicesTab"}) {
                        var button=(RadioButton)win.FindName(tab);
                        button.IsChecked=true;win.UpdateLayout();
                        Check(title.Text==button.Content.ToString(),"section title");
                        Check(list.IsVisible==(tab=="DevicesTab"),"list visibility");
                        Check(search.IsVisible==list.IsVisible,"filters");
                        Check(((ScrollViewer)win.FindName("Vendors")).IsVisible==(tab=="VendorsTab"),"catalog");
                        Check(((ScrollViewer)win.FindName("Updates")).IsVisible==(tab=="UpdatesTab"),"updates");
                    }
                    if(width==790) Render(root,"compact");
                }
                devices.Add(Sample("USB-контроллер","USB","Контроллеры USB","","","",28));
                win.Width=1070;win.Height=685;
                board.Display(pc,new List<DriverOffer>());
                Render(root,"status");
                Check(((DeviceRow)list.Items[0]).Problem && ((DeviceRow)list.Items[0]).Label=="Нет драйвера","missing driver");
                bool sawDialog=false;
                win.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    var dialog=win.OwnedWindows.Cast<Window>().Single();
                    try {
                        dialog.Left=-16000;dialog.Top=-16000;
                        Render((FrameworkElement)dialog.Content,"preview");
                        sawDialog=dialog.Title.StartsWith("Обновление драйверов") && dialog.Height<350;
                    } finally { dialog.Close(); }
                }));
                all.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(sawDialog && win.OwnedWindows.Count==0 && all.IsEnabled,"Update All empty preview");
                for(int i=0;i<80;i++) {
                    search.Text=(i%2==0)?"SAMSUNG":"Realtek";
                    Check(list.Items.Count==(i%2==0?1:2),"rapid filter");
                }
                win.Close();
                Console.WriteLine("Passed {0} UI checks",passed);
                return 0;
            } catch(Exception e) {Console.Error.WriteLine(e);return 1;}
        }
    }
}
