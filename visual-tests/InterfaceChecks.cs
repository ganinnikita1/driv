using System;
using System.IO;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DriverScope
{
    // Both setup test hosts use synthetic records. No PIDs come from the computer.
    internal static class MaintenanceSamples
    {
        internal static DiskCategory[] Disk()
        {
            var items=DiskReview.Preview().Concat(new[]{DiskCleanup.ShaderPreview()}).ToArray();
            for(int i=0;i<items.Length;i++)
            {
                items[i].Available=true;
                items[i].Count=6+i;
                items[i].Bytes=(i+1)*32L*1024*1024;
            }
            return items;
        }

        internal static ProcessSnapshot Memory()
        {
            const long mb=1024L*1024;
            return new ProcessSnapshot {Total=16*1024*mb,Available=5632*mb,Items=new List<ProcessEntry>{
                new ProcessEntry {Name="Редактор",Pid=9201,Started=1001,Bytes=896*mb,CanTrim=true,CanClose=true},
                new ProcessEntry {Name="Браузер",Pid=9202,Started=1002,Bytes=478*mb,CanTrim=true,CanClose=true,Hung=true},
                new ProcessEntry {Name="Проводник",Pid=9203,Started=1003,Bytes=189*mb,Reason="Системный процесс"},
                new ProcessEntry {Name="Заметки",Pid=9204,Started=1004,Bytes=57*mb,CanTrim=true,Reason="Нет окна"}
            }};
        }

        internal static CheckBox Toggle(Window window,string id)
        {
            var stack=(Panel)window.FindName("DiskRows");
            return Descendants(stack).OfType<CheckBox>().Single(b=>AutomationProperties.GetAutomationId(b)==id);
        }

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                yield return child;
                foreach(var item in Descendants(child))yield return item;
            }
        }
    }

    // Tests use sample data only. No driver service, system inventory or network.
    internal static class InterfaceChecks
    {
        static int passed;
        static void Check(bool state,string text)
        {
            if(!state) throw new Exception(text);
            passed++;
        }
        static void Render(FrameworkElement element,string name,Brush backdrop=null)
        {
            element.UpdateLayout();
            element.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            int w = (int)element.ActualWidth, h = (int)element.ActualHeight;
            var target=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
            if(backdrop!=null) {
                var layer=new DrawingVisual();
                using(var drawing=layer.RenderOpen()) drawing.DrawRectangle(backdrop,null,new Rect(0,0,w,h));
                target.Render(layer);
            }
            target.Render(element);
            if(name.StartsWith("setup-") || name=="dark-devices" || name=="dark-compact" || name=="dark-backups")
                CheckMonochrome(target,name);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using(var output=File.Open(name+".png",FileMode.CreateNew)) encoder.Save(output);
            Console.WriteLine("{0} {1} x {2}",name,w,h);
        }
        static void CheckMonochrome(RenderTargetBitmap image,string name)
        {
            int stride=image.PixelWidth*4, total=image.PixelWidth*image.PixelHeight;
            var pixels=new byte[total*4];
            image.CopyPixels(pixels,stride,0);
            int black=0, dark=0, light=0, colored=0, longest=0;
            for(int y=0;y<image.PixelHeight;y++) {
                int run=0;
                for(int i=y*stride;i<(y+1)*stride;i+=4) {
                    int b=pixels[i], g=pixels[i+1], r=pixels[i+2];
                    int low=Math.Min(r,Math.Min(g,b)), high=Math.Max(r,Math.Max(g,b));
                    if(pixels[i+3]==255 && high<=3) black++;
                    if(pixels[i+3]==255 && high<=48) dark++;
                    if(low>=180) light++;
                    // Allow small channel differences and isolated subpixel fringes on text.
                    if(high-low>10) { colored++; longest=Math.Max(longest,++run); }
                    else run=0;
                }
            }
            Console.WriteLine("{0}: colored {1}/{2} ({3:P4}), black {4:P1}, light {5:P1}",
                name,colored,total,(double)colored/total,(double)black/total,(double)light/total);
            Check(colored<=total/1000 && longest<6,name+" contains color accents");
            Check(black>total/12 && dark>total/2,name+" needs a black background");
            Check(light>total/200,name+" missing bright foreground elements");
        }
        static Device Sample(string name,string type,string cat,string vendor,string version,string date,int code=0)
        {
            return new Device {Name=name, ClassName=type, Category=cat, Manufacturer=vendor,Provider=vendor,
                Version=version,Date=date, Inf=version==""?"":"sample.inf", ErrorCode=code, Id="DEMO\\"+name,
                HardwareIds=new[]{"MOCK\\"+name},CompatibleIds=new string[0], Signed=code==0};
        }
        static Color Solid(Brush brush)
        {
            var solid=brush as SolidColorBrush;
            if(solid==null) throw new Exception("Expected a solid colour, got "+brush);
            return solid.Color;
        }
        static double Linear(byte value)
        {
            double s=value/255.0;
            return s<=0.04045 ? s/12.92 : Math.Pow((s+0.055)/1.055,2.4);
        }
        static double Luminance(Color color)
        {
            return 0.2126*Linear(color.R)+0.7152*Linear(color.G)+0.0722*Linear(color.B);
        }
        static void Contrast(Brush text,Brush fill,string label)
        {
            Color fg=Solid(text), bg=Solid(fill);
            double a=Luminance(fg), b=Luminance(bg);
            double ratio=(Math.Max(a,b)+0.05)/(Math.Min(a,b)+0.05);
            Check(fg.A==255 && bg.A==255 && ratio>=4.5,
                String.Format("{0} contrast {1:F2} ({2} on {3})",label,ratio,fg,bg));
        }
        static Border Card(DependencyObject child)
        {
            for(var p=VisualTreeHelper.GetParent(child);p!=null;p=VisualTreeHelper.GetParent(p))
                if(p is Border) return (Border)p;
            throw new Exception("Missing card for "+child);
        }
        static IEnumerable<TextBlock> Labels(DependencyObject root)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++) {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is TextBlock) yield return (TextBlock)child;
                else foreach(var label in Labels(child)) yield return label;
            }
        }
        static void CheckRow(ListBox list,int index,string name)
        {
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
            Check(row!=null && row.IsVisible,"visible row "+name);
            var fill=((Border)row.Template.FindName("Bg",row)).Background;
            var label=Labels(row).First(t=>t.Text==name);
            Contrast(label.Foreground,fill,name);
        }
        static void CheckTheme(Window win,bool dark)
        {
            win.UpdateLayout();
            win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            var page=(Brush)win.FindResource("Page");
            var surface=(Brush)win.FindResource("Surface");
            var list=(ListBox)win.FindName("Rows");
            var card=Card(list);
            var search=(TextBox)win.FindName("SearchBox");
            var frame=(Border)win.FindName("SearchFrame");
            var tab=(RadioButton)win.FindName("DevicesTab");
            var picker=(Button)win.FindName("ThemePicker");
            Check(picker!=null && picker.IsVisible && picker.IsEnabled && picker.ActualHeight>0,"theme picker available");
            Check((string)picker.CommandParameter==(dark?"\uE708":"\uE706"),"theme picker glyph");
            Check(Solid(((Grid)win.Content).Background)==Solid(page) && Solid(win.Background)==Solid(page),"window palette");
            Check(dark ? Luminance(Solid(page))<0.15 : Luminance(Solid(page))>0.75,"page brightness");
            Check(Solid(card.Background)==Solid(surface) && Solid(card.BorderBrush)==Solid((Brush)win.FindResource("Line")),"list card palette");
            Check(dark ? Luminance(Solid(surface))<0.2 : Luminance(Solid(surface))>0.75,"card brightness");
            Contrast((Brush)win.FindResource("Ink"),page,"main text");
            Contrast((Brush)win.FindResource("Sub"),surface,"secondary text");
            Contrast((Brush)win.FindResource("Blue"),surface,"links");
            Contrast(((TextBlock)win.FindName("TitleText")).Foreground,page,"dashboard title");
            Contrast(search.Foreground,frame.Background,"search text");
            Check(tab.IsChecked==true && list.IsVisible && search.IsVisible,"active devices view");
            Contrast(tab.Foreground,tab.Background,"selected navigation item");
            CheckRow(list,0,((DeviceRow)list.Items[0]).Item.Name);
        }
        static void DarkBackups(Window owner,List<Device> samples)
        {
            // Load only the view. Constructing BackupView would read the user's backup store.
            var dialog=(Window)Program.Load("Backups.xaml");
            dialog.Owner=owner;
            dialog.WindowStartupLocation=WindowStartupLocation.Manual;
            dialog.Left=dialog.Top=-16000;
            dialog.ShowActivated=false;
            dialog.ShowInTaskbar=false;
            var list=(ListBox)dialog.FindName("Records");
            list.ItemsSource=samples.Take(4).Select((d,i)=>new BackupRecord {
                Name=d.Name, DeviceId=d.Id, Provider=d.Provider, Version=d.Version, Date=d.Date,
                Inf="oem"+(17+i)+".inf", Created=new DateTime(2025,5,21,15,32,0).AddMinutes(-i)
            }).ToList();
            list.SelectedIndex=0;
            ((TextBlock)dialog.FindName("Status")).Text="Перед заменой driv сохраняет пакет в вашем профиле Windows и проверяет его файлы.";
            ((TextBlock)dialog.FindName("Choice")).Text="Эта версия уже установлена.";
            ((Button)dialog.FindName("Restore")).IsEnabled=false;
            try {
                dialog.Show();
                Render((FrameworkElement)dialog.Content,"dark-backups",dialog.Background);
                Check(Luminance(Solid(dialog.Background))<0.15,"dark backup window");
                Check(Solid(Card(list).Background)==Solid((Brush)dialog.FindResource("Surface")),"backup card");
                var query=(TextBox)dialog.FindName("Query");
                Contrast(query.Foreground,Card(query).Background,"backup search");
                CheckRow(list,1,samples[1].Name);
            } finally { dialog.Close(); }
        }
        static void ThemeChanges(Window win,List<Device> devices)
        {
            var root=(Grid)win.Content;
            var list=(ListBox)win.FindName("Rows");
            var search=(TextBox)win.FindName("SearchBox");
            var updates=(RadioButton)win.FindName("UpdatesTab");
            var devicesTab=(RadioButton)win.FindName("DevicesTab");
            var initial=Solid(root.Background);
            win.Width=1196; win.Height=834;
            search.Text="23.110";
            // Use the ordinary menu and change the preference in memory only.
            var picker=(Button)win.FindName("ThemePicker");
            var menu=Appearance.Menu(picker,Appearance.Choose);
            Check(menu.Items.Count==3 && ((MenuItem)menu.Items[1]).IsChecked,"light mode marked");
            ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check((string)picker.Tag=="Тёмная","dark theme label");
            Check(search.Text=="23.110" && list.Items.Count==1,"dark switch preserves search");
            CheckTheme(win,true);
            search.Clear();
            var busy=(ProgressBar)win.FindName("Busy");
            busy.Visibility=Visibility.Visible;
            win.UpdateLayout();
            Check(((FrameworkElement)busy.Template.FindName("Marquee",busy)).IsVisible,"progress visible");
            busy.Visibility=Visibility.Collapsed;
            System.Windows.Input.Keyboard.ClearFocus();
            Render(root,"dark-devices");
            Check(list.Items.Count==devices.Count && ((TextBlock)win.FindName("Placeholder")).IsVisible,"dark search cleared");
            DarkBackups(win,devices);
            win.Width=790; win.Height=540;
            Render(root,"dark-compact");
            Check(root.ColumnDefinitions[0].ActualWidth==82 && search.ActualWidth>80,"dark compact layout");
            CheckTheme(win,true);
            search.Text="Realtek";
            Check(list.Items.Count==2,"dark search results");
            updates.IsChecked=true;
            menu=Appearance.Menu(picker,Appearance.Choose);
            Check(((MenuItem)menu.Items[2]).IsChecked,"dark mode marked");
            ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            win.UpdateLayout();
            Check(updates.IsChecked==true && ((ScrollViewer)win.FindName("Updates")).IsVisible && !list.IsVisible,"light switch preserves tab");
            Check(Solid(root.Background)==initial,"light background restored, initial="+initial+" final="+Solid(root.Background));
            devicesTab.IsChecked=true;
            Check(search.Text=="Realtek" && list.Items.Count==2,"light switch preserves search");
            search.Clear();
            CheckTheme(win,false);
            menu=Appearance.Menu(picker,Appearance.Choose);
            ((MenuItem)menu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check((string)picker.Tag=="Система","follow Windows");
            Appearance.Choose("Light");
        }
        static Window OpenSetup(Window owner,bool first,SetupServices fake)
        {
            var window=new SetupCenter(owner,first,fake).View;
            window.WindowStartupLocation=WindowStartupLocation.Manual;
            window.Left=window.Top=-16000;
            window.ShowActivated=false; window.ShowInTaskbar=false;
            window.Show(); window.UpdateLayout();
            return window;
        }
        static void SetupChecks(Window owner)
        {
            Appearance.Choose("Dark");
            var installs=new List<string>();
            int shells=0,activations=0,scans=0,reads=0,confirmations=0;
            int memoryReads=0,prompts=0,bin=0,trims=0,closes=0;
            var cleaned=new List<int>();
            var actions=new SetupServices {
                HasManager=()=>true, Elevated=()=>false,
                Installed=app=>Task.FromResult(app.Id=="chrome"),
                Install=app=>{
                    installs.Add(app.Id);
                    return Task.FromResult(new AppInstallResult("Тест",true,false,app.Id=="happ"));
                },
                Licenses=()=>{
                    ++reads;
                    return Task.FromResult(new LicenseInfo {WindowsStatus="Активация Windows не подтверждена.",
                        Windows=new LicenseTools.Request {Host=@"C:\Windows\System32\cscript.exe",Script=@"C:\Windows\System32\slmgr.vbs"}});
                },
                Shell=()=>++shells,
                Windows=()=>{++activations;return Task.FromResult("Тест");},
                Confirm=(w,text)=>{++confirmations;return false;},
                Scan=()=>{
                    ++scans;
                    var items=MaintenanceSamples.Disk();
                    if(scans==2) {items[2].Available=false;items[2].Partial=true;}
                    if(scans==3) throw new IOException();
                    return Task.FromResult(items);
                },
                Clean=(temp,thumbs,shaders)=>{
                    cleaned.Add((temp?1:0)|(thumbs?2:0)|(shaders?4:0));
                    return Task.FromResult(new DiskCleanResult {Count=6,Bytes=19*1024*1024});
                },
                EmptyBin=()=>{++bin;return Task.FromResult("Корзина очищена");},
                ConfirmMaintenance=(w,text)=>{++prompts;return false;},
                Processes=()=>{++memoryReads;return Task.FromResult(MaintenanceSamples.Memory());},
                Trim=p=>{
                    ++trims;
                    return Task.FromResult(new ProcessOutcome {Success=true,Before=p.Bytes,After=p.Bytes/2,
                        Message="Рабочий набор "+p.Name+" — "+Review.Size(p.Bytes)+" → "+Review.Size(p.Bytes/2)+
                            ". При обращении к данным Windows снова загрузит страницы в память."});
                },
                CloseProcess=p=>{++closes;return Task.FromResult(new ProcessOutcome {Success=true,Message="Закрыто"});}
            };
            var window=OpenSetup(owner,true,actions);
            Func<string,Button> button=id=>(Button)window.FindName(id);
            Action<Button> click=b=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Action<string> page=id=>{((RadioButton)window.FindName(id)).IsChecked=true; window.UpdateLayout();};
            var choices=((StackPanel)window.FindName("ProgramsList")).Children.Cast<Border>()
                .Select(b=>((DockPanel)b.Child).Children.OfType<CheckBox>().Single()).ToArray();
            var install=button("InstallApps");
            var terms=(CheckBox)window.FindName("AcceptTerms");
            Check((string)button("SetupClose").Content=="Пропустить","skip first start");
            Check(choices.Length==5 && choices.All(c=>c.IsChecked==false),"clean start");
            Check(!choices[0].IsEnabled && choices.Skip(1).All(c=>c.IsEnabled),"exclude installed apps");
            Check(!install.IsEnabled && !terms.IsEnabled,"no implicit install");
            Check(scans==0 && reads==0 && shells==0 && activations==0,"no implicit admin operations");
            Render((FrameworkElement)window.Content,"setup-programs",window.Background);
            click(button("ChooseAllApps"));
            Check(choices.Count(c=>c.IsChecked==true)==4 && !install.IsEnabled,"select all needs consent");
            terms.IsChecked=true;
            Check(install.IsEnabled && ((TextBlock)window.FindName("StoreNotice")).IsVisible,"explicit acceptance");
            choices[1].IsChecked=false;
            Check(terms.IsChecked==false && !install.IsEnabled,"selection changes reset consent");
            click(button("ChooseAllApps")); terms.IsChecked=true;
            page("ActivationPage");
            Check(terms.IsChecked==false && !install.IsVisible && reads==1 && shells==0,"Windows page");
            Render((FrameworkElement)window.Content,"setup-windows",window.Background);
            var card=(StackPanel)((Border)((StackPanel)window.FindName("LicenseCards")).Children[0]).Child;
            var activate=((DockPanel)card.Children[3]).Children.OfType<Button>().First();
            click(activate);
            Check(confirmations==1 && activations==0,"decline activation");
            click(button("OpenShell"));
            Check(shells==1 && activations==0 && scans==0,"shell only");
            page("DiskPage");
            var summary=(TextBlock)window.FindName("DiskSummary");
            Check(scans==0 && button("AnalyzeDisk").IsVisible && !install.IsVisible,"user starts analysis");
            Func<string,CheckBox> toggle=id=>MaintenanceSamples.Toggle(window,id);
            Check(button("CleanDisk").IsEnabled && toggle("CleanTemp").IsChecked==true &&
                toggle("CleanThumbs").IsChecked==true && toggle("CleanShaders").IsChecked==true &&
                toggle("CleanBin").IsChecked==false && cleaned.Count==0 && bin==0,"safe defaults, no automatic cleanup");
            click(button("CleanDisk"));
            Check(cleaned.SequenceEqual(new[]{7}) && prompts==0 && scans==0 && bin==0,"one click without preview or bin");
            Check(((TextBlock)window.FindName("DiskResult")).Text.Contains("19 МБ"),"show actual cleanup result");
            click(button("AnalyzeDisk"));
            Check(scans==1 && summary.Text.Contains("320 МБ") && button("AnalyzeDisk").IsEnabled,"disk total");
            Check(button("CleanDisk").Content.ToString().Contains("224 МБ"),"estimate excludes unchecked bin");
            Render((FrameworkElement)window.Content,"setup-disk",window.Background);
            toggle("CleanThumbs").IsChecked=false;
            Check(button("CleanDisk").Content.ToString().Contains("160 МБ"),"recompute after excluding thumbnails");
            toggle("CleanThumbs").IsChecked=true;
            toggle("CleanBin").IsChecked=true;
            Check(button("CleanDisk").Content.ToString().Contains("320 МБ"),"estimate with bin selected");
            click(button("CleanDisk"));
            Check(prompts==1 && bin==0 && cleaned.Count==1 && toggle("CleanBin").IsChecked==false &&
                !button("CleanDisk").Content.ToString().Contains("320 МБ"),"decline bin, no cleanup");
            click(button("AnalyzeDisk"));
            Check(summary.Text.Contains("224 МБ") && ((TextBlock)window.FindName("DiskHint")).Text.Contains("неполная"),"partial total");
            toggle("CleanBin").IsChecked=true;
            Check(!button("CleanDisk").Content.ToString().Contains("МБ"),"no misleading exact sum for unknown selected size");
            toggle("CleanBin").IsChecked=false;
            click(button("AnalyzeDisk"));
            Check(summary.Text.Contains("Не удалось") && button("AnalyzeDisk").IsEnabled,"allow retry");
            Check(memoryReads==0 && trims==0 && closes==0,"no hidden memory actions");
            page("MemoryPage");
            var processes=(ListBox)window.FindName("ProcessList");
            var filter=(TextBox)window.FindName("ProcessFilter");
            var trim=button("TrimMemory");
            var close=button("CloseProcess");
            Check(memoryReads==1 && processes.Items.Count==4 && processes.SelectedItem==null &&
                !trim.IsEnabled && !close.IsEnabled,"memory page starts without target");
            Check(!String.IsNullOrWhiteSpace(((TextBlock)window.FindName("MemorySummary")).Text),"memory summary");
            var usage=(ProgressBar)window.FindName("MemoryUsage");
            Check(Math.Abs(usage.Value/usage.Maximum-0.65625)<0.01,"correct RAM usage from available bytes");
            processes.SelectedIndex=1;
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            Check(trim.IsEnabled && close.IsEnabled,"allowed memory actions");
            Render((FrameworkElement)window.Content,"setup-memory",window.Background);
            click(close);
            Check(prompts==2 && closes==0 && trims==0,"decline process close");
            processes.SelectedIndex=2;
            click(trim);click(close);
            Check(!trim.IsEnabled && !close.IsEnabled && trims==0 && closes==0 && prompts==2,"protected row ignores input");
            var onlyHung=(CheckBox)window.FindName("OnlyHung");
            onlyHung.IsChecked=true;
            Check(processes.Items.Count==1 && ((ProcessEntry)processes.Items[0]).Hung,"only unresponsive windows");
            filter.Text="9201";
            Check(processes.Items.Count==0 && !trim.IsEnabled && !close.IsEnabled,"no match disables actions");
            onlyHung.IsChecked=false;
            Check(processes.Items.Count==1 && ((ProcessEntry)processes.Items[0]).Pid==9201,"memory filter by PID");
            filter.Text="рЕДакт";
            Check(processes.Items.Count==1 && ((ProcessEntry)processes.Items[0]).Pid==9201,"memory filter by name");
            processes.SelectedIndex=0;
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            click(trim);
            Check(trims==1 && closes==0 && memoryReads==2 && !String.IsNullOrWhiteSpace(
                ((TextBlock)window.FindName("MemoryResult")).Text),"trim selected row and refresh");
            filter.Clear();
            click(button("RefreshMemory"));
            Check(memoryReads==3 && processes.Items.Count==4,"manual process refresh");
            page("ProgramsPage");
            Check(!install.IsEnabled && installs.Count==0,"return without unexpected install");
            terms.IsChecked=true;click(install);
            Check(installs.SequenceEqual(new[]{"chatgpt","happ"}),"stop at restart");
            Check(!choices[1].IsEnabled && !choices[2].IsEnabled && !install.IsEnabled,"lock installed, reset agreement");
            window.Close();
            actions.Install=app=>{installs.Add(app.Id);return Task.FromResult(AppInstallResult.Timeout());};
            window=OpenSetup(owner,false,actions);
            click(button("ChooseAllApps"));
            ((CheckBox)window.FindName("AcceptTerms")).IsChecked=true;
            click(button("InstallApps"));
            Check(installs.Count==3 && !button("ChooseAllApps").IsEnabled && button("SetupClose").IsEnabled,"timeout stops queue");
            Check(((TextBlock)window.FindName("SetupStatus")).Text.Contains("остановлена"),"timeout feedback");
            window.Close();
            actions.HasManager=()=>false;
            window=OpenSetup(owner,false,actions);
            window.Width=650;window.Height=480;window.UpdateLayout();
            Check((string)button("SetupClose").Content=="Закрыть","manual open");
            Check(!button("InstallApps").IsEnabled && button("GetManager").IsVisible,"no manager fallback");
            foreach(string id in new[]{"ProgramsPage","ActivationPage","DiskPage"}) {
                page(id);
                Check(button("SetupClose").IsVisible && button("SetupClose").ActualWidth>90,"small screen "+id);
                Check(((ScrollViewer)window.FindName(id.Replace("Page","Panel"))).ViewportHeight>80,"small content "+id);
            }
            Render((FrameworkElement)window.Content,"setup-compact",window.Background);
            page("MemoryPage");
            Check(button("SetupClose").IsVisible && button("RefreshMemory").IsVisible &&
                ((FrameworkElement)window.FindName("MemoryPanel")).ActualHeight>80,"compact memory controls");
            var compactList=(ListBox)window.FindName("ProcessList");
            compactList.SelectedIndex=0;
            Render((FrameworkElement)window.Content,"setup-memory-compact",window.Background);
            click(button("TrimMemory"));
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
            window.UpdateLayout();
            Check(trims==2 && compactList.ActualHeight>=36 &&
                ((TextBlock)window.FindName("MemoryResult")).IsVisible,"compact process list lost after long result");
            Render((FrameworkElement)window.Content,"setup-memory-result",window.Background);
            window.Close();
            actions.Elevated=()=>true;actions.HasManager=()=>true;
            window=OpenSetup(owner,false,actions);
            Check(!button("InstallApps").IsEnabled && !button("GetManager").IsVisible,"elevated blocked");
            window.Close();
        }
#if DRIV_STRESS
        static int DashboardStress(Dashboard board)
        {
            var win=board.Window;
            var search=(TextBox)win.FindName("SearchBox");
            var list=(ListBox)win.FindName("Rows");
            var tabs=new[]{"DevicesTab","UpdatesTab","VendorsTab"};
            var all=(Button)win.FindName("UpdateAll");
            var records=Enumerable.Range(0,1600).Select(i=>{
                string id="SAMPLE-"+i.ToString("D5");
                var d=Sample("Adapter "+id,"Net","Сетевые адаптеры","Example","10.1.1.1","01.03.2025");
                d.HardwareIds=new[]{id};
                return d;
            }).ToList();
            var pc=new ComputerSnapshot { Model="Local sample", OS="Windows 11", Cpu="Demo",
                Devices=records.Take(1500).ToList(),Disconnected=records.Skip(1500).ToList() };
            var offers=pc.Devices.Take(48).Select((d,i)=>new DriverOffer{
                Id=new Guid(i+1,0,0,new byte[8]),Revision=1,ClassName="Net",HardwareId=d.HardwareIds[0],
                Title="Test "+i,Version="10.1.1.2",Date="02.03.2025",Optional=i%2==0
            }).ToList();
            int checks=0;
            Action<bool,string> verify=(ok,label)=>{if(!ok) throw new Exception(label); ++checks;};
            search.Clear();
            for(int run=0;run<8;run++)
            {
                bool online=(run%2)==0;
                board.Display(pc,online?offers:null);
                win.Width=run%2==0?790:1196;
                win.Height=run%2==0?540:834;
                win.UpdateLayout();
                verify(list.Items.Count==1500 && all.IsEnabled,"inventory count or busy flag");
                verify(((ItemsControl)win.FindName("Cards")).Items.Count==(online?48:0),"stale offers");
                for(int i=0;i<60;i++)
                {
                    int target=(run*60+i)*37%records.Count;
                    search.Text=records[target].Name.ToLowerInvariant();
                    verify(list.Items.Count==(target<1500?1:0) &&
                        (target>=1500 || ((DeviceRow)list.Items[0]).Item==records[target]),"filter "+target);
                    if (i%10==0)
                    {
                        foreach(string name in tabs.Skip(1).Concat(tabs.Take(1)))
                        {
                            ((RadioButton)win.FindName(name)).IsChecked=true;
                            win.UpdateLayout();
                            verify(list.IsVisible==(name=="DevicesTab"),"tab "+name);
                        }
                        win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle,new Action(()=>{}));
                        verify(list.Items.Count==(target<1500?1:0),"lost filter");
                    }
                }
                search.Clear();
                verify(list.Items.Count==1500,"reset");
            }
            return checks;
        }
#endif
        [STAThread] static int Main()
        {
            try {
                Program.Setup();
                Appearance.Choose("Light");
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
                ThemeChanges(win,devices);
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
                SetupChecks(win);
#if DRIV_STRESS
                Console.WriteLine("Passed {0} dashboard stress checks",DashboardStress(board));
                int extra=SetupStress.Run(win);
                Console.WriteLine("Passed {0} setup stress checks",extra);
#endif
                win.Close();
                Console.WriteLine("Passed {0} UI checks",passed);
                return 0;
            } catch(Exception e) {Console.Error.WriteLine(e);return 1;}
        }
    }
}
