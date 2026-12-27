using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DriverScope
{
    internal sealed partial class Dashboard
    {
        const string SetupKey=@"Software\driv";
        bool setupOpen;

        internal void OfferSetup()
        {
            Window.ContentRendered+=FirstScreen;
        }

        void FirstScreen(object sender,EventArgs args)
        {
            Window.ContentRendered-=FirstScreen;
            try
            {
                using (var key=Registry.CurrentUser.OpenSubKey(SetupKey))
                    if (key!=null && Object.Equals(key.GetValue("SetupSeen"),1)) return;
            }
            catch (Exception ex) { if (!IsProfileError(ex)) throw; }
            if (Window.IsVisible) ShowSetup(true);
        }

        static bool IsProfileError(Exception ex)
        {
            return ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is System.IO.IOException;
        }

        void ShowSetup(bool first,bool disk=false)
        {
            if (setupOpen || installing || choosingUpdates) return;
            setupOpen=true;
            try
            {
                var center=new SetupCenter(Window,first,new SetupServices());
                if (disk) ((RadioButton)center.View.FindName("DiskPage")).IsChecked=true;
                center.View.ShowDialog();
                if (first)
                {
                    try
                    {
                        using (var key=Registry.CurrentUser.CreateSubKey(SetupKey))
                            if (key!=null) key.SetValue("SetupSeen",1,RegistryValueKind.DWord);
                    }
                    catch (Exception ex)
                    {
                        if (!IsProfileError(ex)) throw;
                        Btn("SetupButton").ToolTip="Профиль недоступен для записи. Мастер может открыться снова.";
                    }
                }
            }
            finally { setupOpen=false; }
        }
    }

    // The test suite supplies in-memory implementations for these operations.
    internal sealed class SetupServices
    {
        internal Func<bool> HasManager=()=>AppPackages.WingetAvailable;
        internal Func<bool> Elevated=delegate {
            using (var user=WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        };
        internal Func<AppPackage,Task<bool>> Installed=AppPackages.IsInstalledAsync;
        internal Func<AppPackage,Task<AppInstallResult>> Install=AppPackages.InstallAsync;
        internal Func<Task<LicenseInfo>> Licenses=LicenseTools.ReadAsync;
        internal Func<Task<string>> Windows=LicenseTools.ActivateWindowsAsync;
        internal Action Shell=LicenseTools.OpenPowerShell;
        internal Func<Task<DiskCategory[]>> Scan=()=>Task.Run(()=>DiskReview.Scan());
        internal Func<Window,string,bool> Confirm=(owner,text)=>MessageBox.Show(owner,text,"Активация · driv",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    }

    internal sealed class SetupCenter
    {
        internal readonly Window View;
        readonly SetupServices services;
        sealed class Choice
        {
            public AppPackage App;
            public CheckBox Select;
            public TextBlock Note;
            public bool Installed;
        }
        readonly List<Choice> choices=new List<Choice>();
        bool closed,working,ready,canInstall,stop,loadingLicenses,activation;
        bool scanning,confirming,timedOut;
        const string CheckingLicense="Проверяем лицензию Windows…";
        const string InstallTimeout="Очередь остановлена. Дождитесь завершения WinGet и заново откройте мастер.";
        bool OnPrograms {get {return Item<RadioButton>("ProgramsPage").IsChecked==true;}}
        bool OnDisk {get {return Item<RadioButton>("DiskPage").IsChecked==true;}}
        bool OnLicensePage {get {return Item<RadioButton>("ActivationPage").IsChecked==true;}}
        CheckBox Terms {get {return Item<CheckBox>("AcceptTerms");}}
        Button CloseButton {get {return Item<Button>("SetupClose");}}
        Button InstallButton {get {return Item<Button>("InstallApps");}}
        T Item<T>(string name) where T:class {return (T)View.FindName(name);}
        void Status(string status) { Item<TextBlock>("SetupStatus").Text=status; }
        static Visibility Show(bool yes) {return yes?Visibility.Visible:Visibility.Collapsed;}
        static Brush Ink(string key) {return (Brush)Application.Current.FindResource(key);}

        internal SetupCenter(Window owner,bool first,SetupServices actions)
        {
            services=actions;
            View=(Window)Program.Load("SetupCenter.xaml");
            View.Owner=owner;
            View.Icon=Program.Icon;
            View.MinWidth=Math.Min(View.MinWidth,SystemParameters.WorkArea.Width-12);
            View.MinHeight=Math.Min(View.MinHeight,SystemParameters.WorkArea.Height-12);
            View.Width=Math.Min(View.Width,SystemParameters.WorkArea.Width-12);
            View.Height=Math.Min(View.Height,SystemParameters.WorkArea.Height-12);
            CloseButton.Content=first ? "Пропустить" : "Закрыть";
            CloseButton.Click+=(s,e)=>RequestClose();
            View.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape){e.Handled=true; RequestClose();}};
            View.Closing+=(s,e)=>{if (working){e.Cancel=true; RequestClose();}};
            View.Closed+=(s,e)=>closed=true;
            Item<RadioButton>("ProgramsPage").Checked+=(s,e)=>SelectPage();
            Item<RadioButton>("ActivationPage").Checked+=(s,e)=>SelectPage();
            Item<RadioButton>("DiskPage").Checked+=(s,e)=>SelectPage();
            var shell=Item<Button>("OpenShell");
            shell.Click+=(s,e)=>{
                if (!closed && OnLicensePage && shell.IsEnabled)
                    Open(()=>{ services.Shell(); Status("Открыта пустая консоль PowerShell."); });
            };
            Item<Button>("AnalyzeDisk").Click+=async (s,e)=>await Analyze();
            Item<Button>("OpenStorage").Click+=(s,e)=>Program.Open(View,"ms-settings:storagesense");
            Item<Button>("OpenBin").Click+=(s,e)=>Program.Open(View,"shell:RecycleBinFolder");
            ShowDisk(DiskReview.Preview(),false);
            Item<Button>("CheckLicense").Click+=async (s,e)=>await ReadLicenses(null);
            Item<Button>("GetManager").Click+=(s,e)=>Program.Open(View,"https://apps.microsoft.com/detail/9nblggh4nns1");
            Item<Button>("StoreTerms").Click+=(s,e)=>Open(AppPackages.OpenStoreTerms);
            Item<Button>("ChooseAllApps").Click+=(s,e)=>{
                bool select=choices.Any(c=>c.Select.IsEnabled && c.Select.IsChecked!=true);
                foreach(var c in choices.Where(c=>c.Select.IsEnabled)) c.Select.IsChecked=select;
            };
            Terms.Checked+=(s,e)=>UpdateSelection();
            Terms.Unchecked+=(s,e)=>UpdateSelection();
            InstallButton.Click+=async (s,e)=>await InstallSelected();
            foreach (var app in AppPackages.Catalog()) AddApp(app);
            UpdateSelection();
            View.Loaded+=async (s,e)=>await InspectApps();
        }

        void Open(Action action)
        {
            try { action(); }
            catch (Exception ex) {Status(ex.GetBaseException().Message);}
        }

        static TextBlock Label(string text, int size, bool bold, string brush)
        {
            return new TextBlock {Text=text,TextWrapping=TextWrapping.Wrap,FontSize=size,Foreground=Ink(brush),
                FontWeight=bold ? FontWeights.Bold : FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center};
        }

        static Button ButtonFor(string id,string name,Action action,bool link)
        {
            var b=new Button {Content=name,Margin=new Thickness(6,0,0,0)};
            if (link) b.Style=(Style)Application.Current.FindResource("Link");
            AutomationProperties.SetAutomationId(b,id);
            // A queued click may refer to a card replaced by a completed refresh.
            b.Click+=(s,e)=>{ if (b.IsEnabled && b.IsVisible) action(); };
            return b;
        }

        // Small monochrome, pixel-aligned program symbols.
        static FrameworkElement Symbol(string id)
        {
            string glyph;
            switch(id)
            {
                case "chrome": glyph="M5,1H11V2H13V3H14V5H15V11H14V13H13V14H11V15H5V14H3V13H2V11H1V5H2V3H3V2H5Z M6,5H10V6H11V10H10V11H6V10H5V6H6Z M3,3H4V5H5V7H4V6H3Z M9,4H14V5H9Z M9,11H10V13H9V14H8V13H9Z";break;
                case "chatgpt": glyph="M3,1H13V2H15V12H13V13H8V14H6V15H4V13H2V12H1V3H3Z M3,3V11H6V12H7V11H13V3Z M5,6H7V8H5Z M9,6H11V8H9Z";break;
                case "happ": glyph="M1,3H3V1H13V3H15V13H13V15H3V13H1Z M4,4H6V7H10V4H12V12H10V9H6V12H4Z";break;
                case "deepseek": glyph="M1,6H4V7H6V8H8V7H10V5H12V4H14V3H16V6H15V8H14V10H12V12H10V13H5V12H3V11H2V9H1Z M4,9H6V10H4Z M6,1H8V4H6Z M2,2H4V3H5V5H3V4H2Z";break;
                case "telegram": glyph="M0,7H2V6H4V5H6V4H8V3H10V2H13V1H16V4H15V8H14V12H13V15H11V14H10V13H8V12H7V13H6V14H5V10H4V9H2V8H0Z M5,9H7V8H9V7H10V6H11V5H13V4H11V5H9V6H8V7H6V8H5Z";break;
                default: glyph="M1,1H15V15H1Z M3,3V13H13V3Z";break;
            }
            var path=new System.Windows.Shapes.Path { Data=Geometry.Parse(glyph),Fill=Ink("Ink"),Stretch=Stretch.Uniform,Width=24,Height=24 };
            RenderOptions.SetEdgeMode(path,EdgeMode.Aliased);
            return new Border {Child=path,Margin=new Thickness(0,0,13,0),Width=35,Height=35,
                BorderThickness=new Thickness(1),BorderBrush=Ink("Line"),Background=Ink("Field")};
        }

        void AddApp(AppPackage app)
        {
            var row=new DockPanel {Margin=new Thickness(14,9,10,9)};
            var choice=new Choice {App=app,Note=Label("Проверяем…",12,false,"Sub")};
            var site=ButtonFor("Site_"+app.Id,"Сайт ↗",()=>Open(()=>AppPackages.OpenSite(app)),true);
            var terms=ButtonFor("Terms_"+app.Id,"Условия ↗",()=>Open(()=>AppPackages.OpenTerms(app)),true);
            AutomationProperties.SetName(site,"Сайт "+app.Name);
            AutomationProperties.SetName(terms,"Условия "+app.Name);
            site.ToolTip=app.Site;
            terms.ToolTip=app.TermsUrl;
            DockPanel.SetDock(site,Dock.Right); row.Children.Add(site);
            DockPanel.SetDock(terms,Dock.Right); row.Children.Add(terms);
            var select=choice.Select=new CheckBox {IsEnabled=false,IsChecked=false,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,14,0),ToolTip=app.Source+" / "+app.PackageId};
            AutomationProperties.SetAutomationId(select,"App_"+app.Id);
            AutomationProperties.SetName(select,app.Name);
            select.Checked+=(s,e)=>Changed();
            select.Unchecked+=(s,e)=>Changed();
            row.Children.Add(select);
            row.Children.Add(Symbol(app.Id));
            var block=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Cursor=Cursors.Hand};
            var name=Label(app.Name,15,true,"Ink");
            name.Margin=new Thickness(0,0,0,3);
            block.Children.Add(name); block.Children.Add(choice.Note);
            block.MouseLeftButtonUp+=(s,e)=>{if(select.IsEnabled) select.IsChecked=select.IsChecked!=true;};
            row.Children.Add(block);
            Item<StackPanel>("ProgramsList").Children.Add(new Border {Child=row,
                BorderThickness=new Thickness(0,choices.Count==0?0:1,0,0),BorderBrush=Ink("Line")});
            choices.Add(choice);
        }

        async Task InspectApps()
        {
            bool? elevated;
            try { elevated=services.Elevated(); }
            catch (Exception ex)
            {
                if (!(ex is System.Security.SecurityException || ex is UnauthorizedAccessException ||
                      ex is System.ComponentModel.Win32Exception)) throw;
                elevated=null;
            }
            bool standard=elevated==false;
            canInstall=standard && services.HasManager();
            Item<Button>("OpenShell").IsEnabled=standard;
            if (!standard)
                Item<TextBlock>("ShellHint").Text="Откройте driv с обычными правами для запуска PowerShell. Команда выше загружает и выполняет сторонний код. driv её не запускает.";
            Item<FrameworkElement>("NoManager").Visibility=Show(!canInstall);
            Item<FrameworkElement>("TermsRow").Visibility=Show(canInstall);
            Item<FrameworkElement>("GetManager").Visibility=Show(standard);
            Item<TextBlock>("ManagerHint").Text=!elevated.HasValue
                ? "Не удалось проверить права пользователя. Установка программ недоступна."
                : elevated.Value
                ? "Откройте driv без повышения прав, чтобы установить программы. Установщики сами запросят необходимые разрешения."
                : "WinGet недоступен. Используйте ссылки «Сайт» или установите компонент «Установщик приложений» и заново откройте мастер.";
            await Task.WhenAll(choices.Select(async c=>{
                string note=c.App.Source=="msstore" ? "Microsoft Store" : "WinGet";
                if (c.App.Id=="deepseek") note+="  ·  x64, предварительная версия";
                try { c.Installed=await services.Installed(c.App); }
                catch (Exception) { note+="  ·  Статус не определён"; }
                if (!closed) c.Note.Text=c.Installed?"Уже установлено":note;
            }));
            if (closed) return;
            ready=true;
            UpdateSelection();
        }

        void Changed()
        {
            // Consent applies only to the selection shown at the time.
            Terms.IsChecked=false;
            UpdateSelection();
        }

        void UpdateSelection()
        {
            if (working || closed) return;
            var selected=choices.Where(c=>c.Select.IsChecked==true).ToArray();
            foreach(var c in choices)
                c.Select.IsEnabled=ready && canInstall && c.App.CanInstall && !c.Installed;
            Terms.IsEnabled=canInstall && selected.Length>0;
            InstallButton.IsEnabled=ready && canInstall && selected.Length>0 && Terms.IsChecked==true;
            InstallButton.Content=selected.Length==0?"Установить":"Установить ("+selected.Length+")";
            var all=Item<Button>("ChooseAllApps");
            all.IsEnabled=choices.Any(c=>c.Select.IsEnabled);
            all.Content=all.IsEnabled && !choices.Any(c=>c.Select.IsEnabled && c.Select.IsChecked!=true)?"Снять выбор":"Выбрать все";
            Item<FrameworkElement>("StoreNotice").Visibility=Show(selected.Any(c=>c.App.Source=="msstore"));
            if (OnPrograms) Status(timedOut?InstallTimeout:!ready?"Проверяем установленные программы…":selected.Length==0?
                "Вернуться можно через «Настройка ПК».":Terms.IsChecked==true?
                "Установка пойдёт по очереди. Windows может запросить разрешение.":"Прочитайте и примите условия для выбранных программ.");
        }

        void SelectPage()
        {
            if(working || closed) return;
            Item<FrameworkElement>("ProgramsPanel").Visibility=Show(OnPrograms);
            Item<FrameworkElement>("ActivationPanel").Visibility=Show(OnLicensePage);
            Item<FrameworkElement>("DiskPanel").Visibility=Show(OnDisk);
            InstallButton.Visibility=Show(OnPrograms);
            if (!OnPrograms) Terms.IsChecked=false;
            if (OnDisk) DiskStatus();
            else if (OnLicensePage) ReadOnOpen();
            else UpdateSelection();
        }

        static string Size(long bytes)
        {
            string[] units={"Б","КБ","МБ","ГБ","ТБ"};
            int unit=0;
            double n=bytes;
            while (n>=1024 && unit<units.Length-1) { n/=1024; ++unit; }
            return n.ToString("0.#")+" "+units[unit];
        }

        void DiskStatus()
        {
            if (OnDisk) Status(scanning?"Оцениваем размер файлов…":"driv ничего не удаляет. Очистку вы подтверждаете в Windows.");
        }

        void ShowDisk(DiskCategory[] items,bool measured)
        {
            var rows=Item<StackPanel>("DiskRows");
            rows.Children.Clear();
            foreach (var item in items)
            {
                var line=new DockPanel();
                string value=!measured?"—":!item.Available?"Недоступно":
                    (item.Partial?"≈ ":"")+Size(item.Bytes);
                var amount=Label(value,16,true,"Ink");
                amount.Margin=new Thickness(15,0,0,0);
                DockPanel.SetDock(amount,Dock.Right);
                line.Children.Add(amount);
                var info=new StackPanel();
                string count=measured && item.Available?"  ·  "+item.Count.ToString("N0")+" шт.":"";
                info.Children.Add(Label(item.Title+count,15,true,"Ink"));
                var note=Label(item.Description,13,false,"Sub");
                note.Margin=new Thickness(0,4,0,0);
                info.Children.Add(note);
                line.Children.Add(info);
                rows.Children.Add(new Border {Child=line,Padding=new Thickness(14,11,14,11),BorderBrush=Ink("Line"),
                    BorderThickness=new Thickness(0,rows.Children.Count==0?0:1,0,0)});
            }
            if (!measured) return;
            var known=items.Where(i=>i.Available).ToList();
            bool partial=known.Count!=items.Length || items.Any(i=>i.Partial);
            Item<TextBlock>("DiskSummary").Text=known.Count>0?
                "Общий объём — "+Size(known.Sum(i=>i.Bytes)):"Данные недоступны";
            Item<TextBlock>("DiskHint").Text=partial?"Оценка неполная. Часть файлов недоступна или пропущена.":
                "Размер указан до очистки. Освободиться может меньше.";
        }

        async Task Analyze()
        {
            if (scanning || !OnDisk || closed) return;
            scanning=true;
            var button=Item<Button>("AnalyzeDisk");
            button.IsEnabled=false;
            button.Content="Проверяем…";
            DiskStatus();
            try
            {
                var result=await services.Scan();
                if (!closed) ShowDisk(result,true);
            }
            catch(Exception)
            {
                if (closed) return;
                ShowDisk(DiskReview.Preview(),false);
                Item<TextBlock>("DiskSummary").Text="Не удалось оценить объём";
                Item<TextBlock>("DiskHint").Text="Повторите проверку или откройте параметры Windows.";
            }
            finally
            {
                scanning=false;
                if (!closed) { button.IsEnabled=true; button.Content="Проверить ещё раз"; DiskStatus(); }
            }
        }

        async void ReadOnOpen()
        {
            if (!loadingLicenses) await ReadLicenses(null);
            else Status(CheckingLicense);
        }

        void Working(bool active,bool licensing)
        {
            working=active; activation=licensing;
            Item<FrameworkElement>("ProgramsPanel").IsEnabled=!active;
            Item<FrameworkElement>("ActivationPanel").IsEnabled=!active;
            Item<RadioButton>("ProgramsPage").IsEnabled=Item<RadioButton>("ActivationPage").IsEnabled=Item<RadioButton>("DiskPage").IsEnabled=!active;
            Item<ProgressBar>("SetupProgress").Visibility=Show(active);
            InstallButton.IsEnabled=false;
            CloseButton.IsEnabled=!active || !licensing;
            CloseButton.Content=active && !licensing?"Остановить":"Закрыть";
            if (!active) UpdateSelection();
        }

        void RequestClose()
        {
            if (!working) { View.Close(); return; }
            if (activation) return;
            stop=true;
            CloseButton.IsEnabled=false;
            Status("Дожидаемся завершения текущей установки. Остальные программы пропустим.");
        }

        async Task InstallSelected()
        {
            if (working || !ready || !OnPrograms || !InstallButton.IsEnabled || Terms.IsChecked!=true) return;
            var queue=choices.Where(c=>c.Select.IsEnabled && c.Select.IsChecked==true).ToList();
            if (queue.Count==0) return;
            stop=false;
            Working(true,false);
            int done=0, failed=0;
            bool reboot=false;
            try
            {
                foreach(var c in queue)
                {
                    if (stop || closed) break;
                    Status((done+failed+1)+" из "+queue.Count+"  ·  "+c.App.Name);
                    c.Note.Text="Устанавливаем…";
                    AppInstallResult result;
                    try { result=await services.Install(c.App); }
                    catch(Exception ex) { c.Note.Text=ex.GetBaseException().Message; ++failed; continue; }
                    c.Note.Text=result.Message;
                    c.Installed=result.Success || result.AlreadyInstalled;
                    if(c.Installed) { ++done; c.Select.IsChecked=false; }
                    else ++failed;
                    if(result.NeedsRestart) { reboot=true; break; }
                    if(result.TimedOut) { timedOut=true; canInstall=false; break; }
                }
            }
            finally
            {
                Terms.IsChecked=false;
                Working(false,false);
                if (!timedOut) Status("Готово — "+done+" из "+queue.Count+". "+(failed>0?"Ошибок — "+failed+". ":"")+
                    (reboot?"Перезагрузите компьютер.":stop?"Очередь остановлена.":""));
            }
        }

        async Task ReadLicenses(string outcome)
        {
            if (loadingLicenses || confirming || closed || !OnLicensePage) return;
            loadingLicenses=true;
            var list=Item<StackPanel>("LicenseCards");
            list.Children.Clear();
            Item<Button>("CheckLicense").IsEnabled=false;
            Status(CheckingLicense);
            LicenseInfo info;
            try {info=await services.Licenses();}
            catch (Exception) {info=new LicenseInfo{ WindowsStatus="Не удалось проверить Windows."};}
            finally {loadingLicenses=false;}
            if (closed) return;
            list.Children.Add(LicenseCard("Windows",info.WindowsStatus,info.WindowsCommand,info.CanActivateWindows));
            Item<Button>("CheckLicense").IsEnabled=true;
            if (OnLicensePage && Item<TextBlock>("SetupStatus").Text==CheckingLicense)
                Status(outcome ?? "При активации Windows может запросить права администратора.");
        }

        Border LicenseCard(string name,string status,string command,bool allowed)
        {
            var panel=new StackPanel();
            var header=new DockPanel();
            var settings=ButtonFor("Open"+name,"Открыть параметры ↗",
                ()=>Open(LicenseTools.OpenWindows),true);
            DockPanel.SetDock(settings,Dock.Right); header.Children.Add(settings);
            header.Children.Add(Label(name,18,true,"Ink"));
            panel.Children.Add(header);
            var details=Label(status,13,false,"Sub");
            details.Margin=new Thickness(0,4,0,8);
            panel.Children.Add(details);
            if (allowed)
            {
                var cmd=new TextBox {Text=command,IsReadOnly=true,FontSize=12,TextWrapping=TextWrapping.Wrap,Padding=new Thickness(8),
                    Margin=new Thickness(0,2,0,8)};
                AutomationProperties.SetName(cmd,"Команда PowerShell для "+name+" с правами администратора");
                panel.Children.Add(cmd);
                var actions=new DockPanel();
                var activate=ButtonFor("Activate"+name,"Активировать "+name,async ()=>await Activate(),false);
                DockPanel.SetDock(activate,Dock.Right);
                var copy=ButtonFor("Copy"+name,"Копировать",()=>Open(()=>{Clipboard.SetText(command);Status("Команда скопирована.");}),true);
                DockPanel.SetDock(copy,Dock.Right);
                actions.Children.Add(activate);
                actions.Children.Add(copy);
                actions.Children.Add(Label("PowerShell от администратора",12,false,"Sub"));
                panel.Children.Add(actions);
            }
            return new Border {Child=panel,Padding=new Thickness(15,9,15,12),Background=Ink("Surface"),
                BorderThickness=new Thickness(1),BorderBrush=Ink("Line"),CornerRadius=new CornerRadius(2), Margin=new Thickness(0,0,0,11)};
        }

        async Task Activate()
        {
            if (working || confirming || closed || loadingLicenses || !OnLicensePage) return;
            string message="Запросить активацию Windows по установленной лицензии?";
            // A modal confirmation pumps dispatcher events before it returns.
            confirming=true;
            try { if (!services.Confirm(View,message) || closed || !OnLicensePage) return; }
            finally { confirming=false; }
            Working(true,true);
            Status("Выполняем запрос активации…");
            string result;
            try { result=await services.Windows(); }
            catch (Exception ex) { result=ex.GetBaseException().Message; }
            try { await ReadLicenses(result); }
            finally { Working(false,false); }
        }
    }
}
