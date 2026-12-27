using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DriverScope
{
    // Test-only host for the real WPF content. Never opens a native window,
    // requests focus, creates an installer or calls the Windows driver service.
    internal sealed class QueueTestWindow : Window
    {
        internal static Action<QueueTestWindow,FrameworkElement> Inspect;
        public new Window Owner {get;set;}
        public new bool? DialogResult {get;set;}
        public new bool? ShowDialog()
        {
            try { return InspectContent(); }
            finally { Close(); }
        }
        bool? InspectContent()
        {
            Style=(Style)Application.Current.FindResource(typeof(Window));
            var root=(FrameworkElement)Content;
            Content=null;
            TextElement.SetFontFamily(root,FontFamily);
            TextElement.SetFontSize(root,FontSize);
            TextElement.SetForeground(root,Foreground);
            TextOptions.SetTextFormattingMode(root,TextFormattingMode.Display);
            root.UseLayoutRounding=true;
            var size=new Size(Width-16,Height-39);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var cancel=QueueInterfaceChecks.Controls<Button>(root).Single(b=>b.IsCancel);
            cancel.Click+=(s,e)=>DialogResult=false;
            var inspect=Inspect;
            Inspect=null;
            if (inspect==null) throw new Exception("Unexpected preview.");
            inspect(this,root);
            if (DialogResult==null) throw new Exception("No terminal UI action.");
            return DialogResult;
        }
    }

    internal sealed partial class Dashboard
    {
        internal void PreviewSample()
        {
            if (!online || busy || pc==null) throw new Exception("Synthetic results must already be loaded.");
            Btn("UpdateAll").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
    }

    internal static partial class QueueInterfaceChecks
    {
        const string A="Intel Wi-Fi 6E AX211", B="Realtek PCIe GbE", Alt="Intel Wi-Fi 6E AX211 · альтернативный пакет",
            Old="Realtek PCIe GbE · предыдущая версия", License="Учебный пример лицензии. Условия относятся только к тестовому пакету.";
        static int passed;
        static bool dark;
        static double Luminance(Brush value)
        {
            var brush=value as SolidColorBrush;
            if (brush==null || brush.Color.A!=255 || brush.Opacity!=1)
                throw new Exception("A solid theme brush is required for contrast checks.");
            var c=brush.Color;
            return 0.2126*c.ScR+0.7152*c.ScG+0.0722*c.ScB;
        }
        static bool Readable(Brush text,Brush background)
        {
            double a=Luminance(text), b=Luminance(background);
            return (Math.Max(a,b)+0.05)/(Math.Min(a,b)+0.05)>=4.5;
        }
        static void Check(bool success,string message)
        {
            if (!success) throw new Exception("FAIL " + message);
            Console.WriteLine("PASS " + message);
            ++passed;
        }
        internal static IEnumerable<T> Controls<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T) yield return (T)child;
                foreach(var e in Controls<T>(child)) yield return e;
            }
        }
        static bool Text(FrameworkElement root,string value)
        {
            return Controls<TextBlock>(root).Any(t=>t.Text.Contains(value));
        }
        static Button Button(FrameworkElement root,string value)
        {
            return Controls<Button>(root).Single(b=>Object.Equals(b.Content,value));
        }
        static void Click(Button b)
        {
            if(!b.IsEnabled) throw new Exception("Attempted disabled action " + b.Content);
            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }
        static void Toggle(CheckBox box)
        {
            if(!box.IsEnabled) throw new Exception("Disabled checkbox.");
            ((IToggleProvider)new CheckBoxAutomationPeer(box).GetPattern(PatternInterface.Toggle)).Toggle();
        }
        static void Capture(FrameworkElement root,string name)
        {
            root.UpdateLayout();
            int width=(int)root.ActualWidth,height=(int)root.ActualHeight;
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var output=File.Open((dark?"dark-":"light-")+name+".png",FileMode.CreateNew)) encoder.Save(output);
        }
        static Device Adapter(string id,string name,string maker)
        {
            return new Device {Id="DEMO\\"+id,HardwareIds=new[]{"MOCK\\"+id},CompatibleIds=new string[0],
                ClassName="Net",Category="Сетевые адаптеры",Name=name,Manufacturer=maker,Provider=maker,
                Version="2.0.0.1",Inf="demo.inf",Date="01.03.2025",Signed=true};
        }
        static DriverOffer Offer(Device d,string title,string version,bool optional=false)
        {
            return new DriverOffer {Id=Guid.NewGuid(),Revision=1,Title=title,ClassName=d.ClassName,Manufacturer=d.Provider,
                Model=d.Name,HardwareId=d.HardwareIds[0],Version=version,Date="02.03.2026",Optional=optional,
                Eula=title==A?License:"",Bytes=optional?0:1048576};
        }
        static void Selection(QueueTestWindow window,FrameworkElement root)
        {
            Check(window.Title.StartsWith("Обновление драйверов") && Text(root,"Выберите обновления"),"populated preview");
            var surface=(Brush)Application.Current.FindResource("Surface");
            var page=((Border)root).Background;
            var title=Controls<TextBlock>(root).First(t=>t.Text=="Выберите обновления");
            Check((Luminance(page)<0.18)==dark && Readable(title.Foreground,page),"page and heading use the selected theme");
            var cards=Controls<Border>(root).Where(b=>b.Child is DockPanel).ToArray();
            Check(cards.Length==4 && cards.All(b=>b.Background==surface) && (Luminance(surface)<0.18)==dark,
                "all eligible and blocked cards use themed surfaces");
            var boxes=Controls<CheckBox>(root).ToDictionary(b=>AutomationProperties.GetName(b));
            var next=Button(root,"Продолжить");
            Check(boxes.Count==3 && !boxes.ContainsKey(Old) && Text(root,Old) &&
                Text(root,"Вне очереди") && Text(root,"Номер версии ниже"),"downgrade excluded with explanation");
            Check(boxes[A].IsChecked==true && boxes[B].IsChecked==true && boxes[Alt].IsChecked==false,
                "two required packages selected, optional off");
            Check(next.IsEnabled && Text(root,"Выбрано — 2") && Text(root,"2 МБ"),"initial count and size");
            Capture(root,"selection");
            Toggle(boxes[Alt]);
            Check(boxes[A].IsChecked==false && boxes[B].IsChecked==true && boxes[Alt].IsChecked==true &&
                Text(root,"Выбрано — 2") && Text(root,"неизвестный размер"),"alternative replaces original without affecting second adapter");
            Toggle(boxes[B]);
            Check(Text(root,"Выбрано — 1") && next.IsEnabled,"single selected package");
            Toggle(boxes[Alt]);
            Check(Text(root,"Выбрано — 0") && !next.IsEnabled,"empty selection blocks Continue");
            Toggle(boxes[A]);
            Check(Text(root,"Выбрано — 1") && next.IsEnabled,"reselect restores Continue");
            Toggle(boxes[B]);
            var cancel=Button(root,"Отмена");
            Check(cancel.IsCancel,"cancel button designated");
            Click(cancel);
        }
        static void Consent(QueueTestWindow window,FrameworkElement root)
        {
            Check(window.Title.StartsWith("Подтверждение установки"),"confirmation title");
            var license=Controls<TextBox>(root).Single();
            Check(license.IsReadOnly && license.Text==License,"license text is read-only and matches selected offer");
            var consent=Controls<CheckBox>(root).Single();
            var action=Button(root,"Скачать и установить");
            Check((Luminance(license.Background)<0.18)==dark && Readable(license.Foreground,license.Background),
                "license text contrast at least 4.5 to 1");
            Check(Readable(((TextBlock)consent.Content).Foreground,((Border)root).Background),
                "consent text contrast at least 4.5 to 1");
            Check(consent.IsChecked==false && !action.IsEnabled && Text(root,"принимаю показанные лицензионные условия"),
                "explicit consent required");
            var path=Controls<TextBlock>(root).Single(t=>t.Text.StartsWith("Копии перед заменой"));
            path.Text=path.Text.Replace(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"%LOCALAPPDATA%");
            Capture(root,"license");
            Toggle(consent);
            Check(action.IsEnabled,"consent enables action");
            Toggle(consent);
            Check(!action.IsEnabled,"revoking consent blocks action");
            Click(Button(root,"Отмена"));
        }
        static void RunTheme(Application app)
        {
            Console.WriteLine(dark?"Dark theme":"Light theme");
            Appearance.Apply(dark);
            var a=Adapter("WIFI",A,"Intel");
            var b=Adapter("ETH",B,"Realtek");
            var pc=new ComputerSnapshot { Model="Демонстрационный компьютер",OS="Windows 11",Cpu="Demo",RamGB=16,
                Devices=new List<Device>{a,b},Disconnected=new List<Device>() };
            var offers=new List<DriverOffer>{Offer(a,A,"3.0.0.0"),Offer(b,B,"3.0.0.1"),Offer(a,Alt,"4.0.0.0",true),Offer(b,Old,"1.0.0.0")};
            var board=new Dashboard();
            board.Display(pc,offers);
            var all=(Button)board.Window.FindName("UpdateAll");
            Check(all.IsEnabled && ((TextBlock)board.Window.FindName("AllLabel")).Text=="Обновить всё  ·  2",
                "dashboard count matches default selection");
            QueueTestWindow.Inspect=Selection;
            board.PreviewSample();
            Check(QueueTestWindow.Inspect==null && all.IsEnabled,"cancel returns to enabled dashboard");

            var plan=BatchEntry.Plan(pc,offers.Select(o=>new Review(pc,o)),new VendorResult[0]);
            QueueTestWindow.Inspect=(w,root)=>{
                var boxes=Controls<CheckBox>(root).ToDictionary(box=>AutomationProperties.GetName(box));
                Toggle(boxes[Alt]);
                Toggle(boxes[A]);
                Check(boxes[Alt].IsChecked==false && boxes[A].IsChecked==true,"conflict replacement works in reverse");
                Click(Button(root,"Продолжить"));
            };
            // This call returns data to this method only. No queue engine is created.
            var selected=QueueView.Choose(null,plan,false);
            Check(selected.Count==2 && selected.Any(x=>x.Title==A) && selected.Any(x=>x.Title==B) &&
                BatchEntry.Consistent(selected),"Continue returns only chosen entries");
            QueueTestWindow.Inspect=Consent;
            Check(QueueView.Choose(null,selected,true)==null,"cancel on confirmation returns no selection");

            var vendor=new VendorResult{ Brand="Intel",Package=true,Kind="intel-exe",Current=a.Version,
                DeviceId=a.Id,Title="Intel Wi-Fi · пакет производителя",NativeVersion="3.1.0.3",Url="https://www.intel.com/",
                DownloadUrl="https://downloadmirror.intel.com/999999/WiFi-Sample.exe"};
            var catalog=BatchEntry.Plan(pc,new Review[0],new[]{vendor});
            QueueTestWindow.Inspect=(w,root)=>{
                Check(Text(root,"Windows Update не завершил поиск") && Text(root,"Показаны только предложения производителей."),
                    "partial lookup warning");
                Check(Controls<CheckBox>(root).Count()==1 && Text(root,vendor.Title) && Button(root,"Продолжить").IsEnabled,
                    "only eligible manufacturer package in partial results");
                Capture(root,"partial");
                Click(Button(root,"Отмена"));
            };
            Check(QueueView.Choose(null,catalog,false,true)==null,"cancel partial results");
            Check(app.Windows.Cast<Window>().All(w=>!w.IsActive && !w.IsVisible &&
                PresentationSource.FromVisual(w)==null),"no native windows shown or activated");
        }
        [STAThread] static int Main()
        {
            try
            {
                var app=Program.Setup();
#if DRIV_QUEUE_STRESS
                app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
                RunStress(app);
#else
                dark=false;
                RunTheme(app);
                dark=true;
                RunTheme(app);
                Console.WriteLine("Passed {0} WPF checks. Synthetic data only. Native dialog hosting and elevation disabled.",passed);
#endif
                return 0;
            }
            catch(Exception e) {Console.WriteLine(e);return 1;}
        }
    }
}
