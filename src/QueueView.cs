using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace DriverScope
{
    internal sealed partial class Dashboard
    {
        bool choosingUpdates;

        internal bool HasInstallableVendors()
        {
            return pc != null && BatchEntry.Plan(pc,new Review[0],vendors).Any(e => e.Available);
        }

        void PlanUpdates(VendorResult single)
        {
            if (busy || pc==null || choosingUpdates) return;
            var options=single==null ? BatchEntry.Plan(pc,offers,vendors) : BatchEntry.Plan(pc,new Review[0],new[]{single});
            if (single!=null && options.Count==0) return;
            List<BatchEntry> selection;
            choosingUpdates=true;
            try { selection=QueueView.Choose(Window,options,false,single==null && !online,single==null && CatalogUnavailable); }
            finally { choosingUpdates=false; }
            if (selection!=null && BatchEntry.Consistent(selection))
                RunElevated("--batch " + String.Join(" ",selection.Select(e=>e.Id)));
        }

        void DownloadOnly(VendorResult item)
        {
            if (busy || !vendors.Contains(item) || !item.Direct) return;
            var picker=new SaveFileDialog {Title="Сохранить подписанный установщик без запуска",
                FileName=Path.GetFileName(new Uri(item.DownloadUrl).AbsolutePath),DefaultExt=".exe",Filter="Пакет EXE (*.exe)|*.exe",OverwritePrompt=false};
            do
            {
                if (picker.ShowDialog(Window)!=true) return;
                if (!File.Exists(picker.FileName)) break;
                MessageBox.Show(Window,"Файл уже существует. Выберите другое имя.","driv");
            } while (true);
            var view=new QueueView("Загрузка пакета",Window);
            view.Download(item,picker.FileName);
        }
    }

    internal sealed class QueueView
    {
        static Brush Ink(string key) { return (Brush)Application.Current.FindResource(key); }
        static TextBlock Label(string s,int size,bool bold=false,string color="Ink")
        {
            return new TextBlock { Text=s, TextWrapping=TextWrapping.Wrap,FontSize=size,Foreground=Ink(color),
                FontWeight=bold ? FontWeights.SemiBold : FontWeights.Normal,Margin=new Thickness(0,0,0,6) };
        }
        static Button Button(string name,bool blue=false)
        {
            var b=new Button { Content=name,Height=38,MinWidth=100,Margin=new Thickness(8,0,0,0) };
            if(blue)b.Style=(Style)Application.Current.FindResource("Primary");
            return b;
        }
        static Window Dialog(Window owner,string title,int w,int h)
        {
            var window=new Window{Icon=Program.Icon,Title=title+"   ·   driv", Width=w,Height=Math.Min(h,SystemParameters.WorkArea.Height-20),
                MinWidth=560,MinHeight=345,WindowStartupLocation=owner==null? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner };
            if(owner!=null) { window.Owner=owner; window.ShowInTaskbar=false; }
            return window;
        }

        public static bool Valid(string[] args)
        {
            return args!=null && args.Length>1 && args.Length<=BatchEntry.Limit+1 && args[0]=="--batch" &&
                args.Skip(1).All(s=>s!=null && Regex.IsMatch(s,@"\A[WV][0-9A-F]{64}\z")) &&
                args.Skip(1).Distinct().Count()==args.Length-1;
        }

        internal static void BindChoices(Dictionary<BatchEntry,CheckBox> controls,Action changed)
        {
            bool replacing=false;
            Action refresh=()=>{
                var picked=controls.Keys.Where(e=>e.Selected).ToList();
                foreach (var pair in controls)
                    pair.Value.IsEnabled=picked.Count<BatchEntry.Limit || pair.Key.Selected || picked.Any(pair.Key.Conflict);
                changed();
            };
            foreach (var choice in controls)
            {
                var entry=choice.Key;
                var toggle=choice.Value;
                toggle.Checked+=(s,e)=>{
                    if (!toggle.IsEnabled) { toggle.IsChecked=false; return; }
                    replacing=true;
                    try
                    {
                        foreach(var pair in controls)
                            if(pair.Key!=entry && pair.Key.Selected && entry.Conflict(pair.Key)) pair.Value.IsChecked=false;
                        entry.Selected=true;
                    }
                    finally { replacing=false; }
                    refresh();
                };
                toggle.Unchecked+=(s,e)=>{entry.Selected=false; if (!replacing) refresh();};
            }
            refresh();
        }

        internal static string EstimatedSize(IEnumerable<BatchEntry> picked)
        {
            long total=0;
            bool unknown=false;
            foreach (var item in picked)
            {
                long bytes=item.Bytes;
                if (bytes<=0) { unknown=true; continue; }
                if (bytes>long.MaxValue-total) return "    ·    размер неизвестен";
                total+=bytes;
            }
            if (total==0) return unknown ? "    ·    размер неизвестен" : "";
            return "    ·    ≈ "+Review.Size(total)+(unknown?" + неизвестный размер":"");
        }

        public static List<BatchEntry> Choose(Window owner, List<BatchEntry> list,bool elevated,bool partial=false,bool catalogMissing=false)
        {
            var w=Dialog(owner,elevated ? "Подтверждение установки" : "Обновление драйверов",798,685);
            if (list.Count==0 && !elevated)
            {
                w.MinWidth=460;
                w.MinHeight=220;
                w.Width=536;
                w.Height=(partial || catalogMissing)?285:236;
            }
            var frame=new DockPanel();
            w.Content=new Border {Background=Ink("Page"),Padding=new Thickness(24,18,24,18),Child=frame};
            var top=new StackPanel();
            DockPanel.SetDock(top,Dock.Top); frame.Children.Add(top);
            bool available=list.Any(e=>e.Available);
            top.Children.Add(Label(elevated ? "Подтвердите установку" : available ? "Выберите обновления" : "Нет пакетов для автоматической установки",22,true));
            if (partial) top.Children.Add(Label("Windows Update не завершил поиск. Показаны только предложения производителей.",14,true));
            if (catalogMissing) top.Children.Add(Label("Не все каталоги производителей доступны. Повторите поиск позже.",14,true));
            if (available) top.Children.Add(Label(elevated ? "Сохраните работу и подключите питание. Пакеты будут установлены по очереди. При ошибке или запросе перезагрузки очередь остановится." :
                "Для каждого устройства можно выбрать один пакет. Необязательные обновления Windows по умолчанию исключены. Установщик производителя может открыть свой мастер.",14,false,"Sub"));
            var bottom=new StackPanel{Margin=new Thickness(0,12,0,0)};
            DockPanel.SetDock(bottom,Dock.Bottom); frame.Children.Add(bottom);
            var notice=Label(elevated ? "Копии перед заменой — "+BackupStore.Root :
                "После выбора Windows запросит права администратора. Перед установкой driv повторно проверит пакеты и сохранит текущие драйверы.",13,false,"Sub");
            string defaultNotice=notice.Text;
            if (available) bottom.Children.Add(notice);
            var check=new CheckBox { Content=new TextBlock {Text=list.Any(e=>e.Windows!=null && !String.IsNullOrEmpty(e.Windows.Offer.Eula))
                ? "Подтверждаю установку и принимаю показанные лицензионные условия" : "Подтверждаю загрузку и установку перечисленных пакетов",TextWrapping=TextWrapping.Wrap},
                Margin=new Thickness(0,4,0,7) };
            if(elevated)bottom.Children.Add(check);
            var footer=new DockPanel {Margin=new Thickness(0,6,0,0)};
            bottom.Children.Add(footer);
            var next=Button(elevated ? "Скачать и установить" : "Продолжить",true);
            var cancel=Button(available ? "Отмена" : "Закрыть");
            cancel.IsCancel=true;
            DockPanel.SetDock(next,Dock.Right); DockPanel.SetDock(cancel,Dock.Right);
            if(available)footer.Children.Add(next);
            footer.Children.Add(cancel);
            var total=Label("",13,true,"Blue"); total.VerticalAlignment=VerticalAlignment.Center; footer.Children.Add(total);
            var body=new StackPanel{Margin=new Thickness(0,0,9,0)};
            frame.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
            var controls=new Dictionary<BatchEntry,CheckBox>();
            Action update=()=>{
                var picked=list.Where(e=>e.Selected).ToList();
                bool valid=BatchEntry.Consistent(picked);
                total.Text=available ? "Выбрано — "+picked.Count+EstimatedSize(picked) : "";
                if (!elevated) notice.Text=picked.Count==BatchEntry.Limit && controls.Values.Any(c=>!c.IsEnabled)
                    ? "Выбрано максимум пакетов ("+BatchEntry.Limit+"). Снимите отметку, чтобы добавить другой пакет. Для того же устройства можно сразу выбрать замену."
                    : defaultNotice;
                if (picked.Count>0 && !valid) total.Text="Выберите один пакет для каждого устройства (максимум "+BatchEntry.Limit+").";
                next.IsEnabled=valid && (!elevated || check.IsChecked==true);
            };
            bool skipped=false;
            foreach(var entry in list)
            {
                if (!entry.Available && !skipped)
                {
                    skipped=true;
                    var skip=Label("Вне очереди",15,true,"Sub"); skip.Margin=new Thickness(0,14,0,0);
                    body.Children.Add(skip);
                }
                var details=new StackPanel();
                var grid=new DockPanel();
                if (entry.Available && !elevated)
                {
                    var toggle=new CheckBox{IsChecked=entry.Selected,Margin=new Thickness(0,3,12,0),VerticalAlignment=VerticalAlignment.Top,ToolTip=entry.Title};
                    System.Windows.Automation.AutomationProperties.SetName(toggle,entry.Title);
                    controls[entry]=toggle;
                    DockPanel.SetDock(toggle,Dock.Left);grid.Children.Add(toggle);
                }
                details.Children.Add(Label(entry.Source,12,true,entry.Available?"Blue":"Sub"));
                details.Children.Add(Label(entry.Title,15,true));
                if (!String.IsNullOrEmpty(entry.Summary)) details.Children.Add(Label(entry.Summary,13,false,"Sub"));
                if (entry.Available && entry.Vendor!=null)
                {
                    var file=Label(new Uri(entry.Vendor.DownloadUrl).Host + "    ·    " + Path.GetFileName(new Uri(entry.Vendor.DownloadUrl).AbsolutePath),12,false,"Sub");
                    details.Children.Add(file);
                    if (entry.Vendor.Brand=="AMD") details.Children.Add(Label("Комплект AMD может установить приложение Adrenalin и дополнительные компоненты. Для ноутбука сначала сверьте рекомендации его производителя.",13));
                }
                if (!entry.Available) details.Children.Add(Label(entry.Block,13));
                if (elevated && entry.Windows!=null && !String.IsNullOrEmpty(entry.Windows.Offer.Eula))
                    details.Children.Add(new TextBox {Text=entry.Windows.Offer.Eula,TextWrapping=TextWrapping.Wrap,Height=126,Padding=new Thickness(7),
                        IsReadOnly=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
                grid.Children.Add(details);
                body.Children.Add(new Border { Background=Ink("Surface"),BorderBrush=Ink("Line"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(2),
                    Padding=new Thickness(15,12,14,7),Margin=new Thickness(0,9,0,0),Child=grid });
            }
            if (list.Count==0) body.Children.Add(Label("Проверенные источники не предложили подходящих драйверов.",14,false,"Sub"));
            check.Checked+=(s,e)=>update(); check.Unchecked+=(s,e)=>update();
            next.Click+=(s,e)=>{ if (next.IsEnabled) w.DialogResult=true; };
            BindChoices(controls,update);
            // A queued click must not survive revoked consent or an invalid selection.
            if (w.ShowDialog()!=true || (elevated && check.IsChecked!=true)) return null;
            var accepted=list.Where(e=>e.Selected).ToList();
            return BatchEntry.Consistent(accepted) ? accepted : null;
        }

        readonly Window window;
        readonly TextBlock heading,info,size;
        readonly ProgressBar bar;
        readonly StackPanel log;
        readonly ScrollViewer scroll;
        readonly Button stop;
        readonly CancellationTokenSource cancellation=new CancellationTokenSource();
        bool working=true;
        int code=1;

        public QueueView(string title,Window owner=null)
        {
            window=Dialog(owner,title,675,486);
            var layout=new DockPanel();
            window.Content=new Border {Padding=new Thickness(23), Child=layout};
            var head=new StackPanel();
            DockPanel.SetDock(head,Dock.Top); layout.Children.Add(head);
            heading=Label(title,21,true); info=Label("Подготовка…",14,false,"Sub"); size=Label("",13,false,"Blue");
            bar=new ProgressBar { Height=5,IsIndeterminate=true, Margin=new Thickness(0,10,0,7) };
            head.Children.Add(heading);head.Children.Add(info);head.Children.Add(bar);head.Children.Add(size);
            stop=Button("Остановить");
            stop.HorizontalAlignment=HorizontalAlignment.Right;
            stop.Margin=new Thickness(0,10,0,0);
            DockPanel.SetDock(stop,Dock.Bottom); layout.Children.Add(stop);
            log=new StackPanel();
            scroll=new ScrollViewer{Content=log,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            layout.Children.Add(scroll);
            stop.Click+=(s,e)=>{if(working) Cancel();else window.Close();};
            window.Closing+=(s,e)=>{if(working){e.Cancel=true;Cancel();}};
        }

        void Cancel()
        {
            if (cancellation.IsCancellationRequested) return;
            cancellation.Cancel();
            stop.IsEnabled=false;
            info.Text="Останавливаем очередь. Дождитесь окончания текущей операции Windows или работы установщика.";
        }
        void Report(string s)
        {
            window.Dispatcher.Invoke(()=>{
                if(!cancellation.IsCancellationRequested)info.Text=s;
                size.Text="";bar.IsIndeterminate=true;
            });
        }
        void Progress(long read,long length)
        {
            window.Dispatcher.Invoke(()=>{
                bar.IsIndeterminate=length<=0;
                if(length>0)bar.Value=100.0*read/length;
                size.Text=Review.Size(read)+(length>0 ? " из "+Review.Size(length)+"   ·   "+(int)bar.Value+"%":"");
            });
        }
        void Note(string message)
        {
            var text=Label(message,14);
            text.Margin=new Thickness(0,6,10,6);
            log.Children.Add(text);
            scroll.ScrollToEnd();
        }
        void Finish(string title,string message)
        {
            working=false;
            heading.Text=title; info.Text=message;
            bar.Visibility=Visibility.Collapsed; size.Visibility=Visibility.Collapsed;
            stop.IsEnabled=true; stop.Content="Закрыть"; stop.IsCancel=true;
        }

        public void Download(VendorResult item,string path)
        {
            window.Loaded+=async(s,e)=>{
                try
                {
                    info.Text=item.Title;
                    Note(new Uri(item.DownloadUrl).Host + "\n" + path);
                    string signer=await Task.Run(()=>PackageDownload.Fetch(item.Brand,item.DownloadUrl,item.SHA256,path,Progress,cancellation.Token,item.Url));
                    Finish("Пакет сохранён без запуска","Подпись проверена. Издатель — "+signer);
                }
                catch(OperationCanceledException){ Finish("Загрузка отменена","Загрузка остановлена по вашему запросу."); }
                catch(Exception ex){ Finish("Загрузка не завершена",ex.Message); }
            };
            window.ShowDialog();
            cancellation.Dispose();
        }

        internal static async Task<bool> RunSelected(IEnumerable<BatchEntry> entries,CancellationToken cancel,
            Func<BatchEntry,Task<bool>> install,Action<BatchEntry> starting,Action<BatchEntry> completed)
        {
            foreach (var entry in entries)
            {
                cancel.ThrowIfCancellationRequested();
                starting(entry);
                cancel.ThrowIfCancellationRequested();
                if (await install(entry)) return true;
                completed(entry);
            }
            return false;
        }

        async void Run(string[] ids)
        {
            var engine=new QueueEngine(cancellation.Token,Report,Progress);
            int done=0;
            bool approved=false;
            try
            {
                var fresh=await engine.Resolve(ids);
                foreach(var entry in fresh)entry.Selected=true;
                cancellation.Token.ThrowIfCancellationRequested();
                if (Choose(window,fresh,true)==null)
                {
                    working=false;window.Close();return;
                }
                approved=true;
                using (var gate=new InstallationLock())
                {
                    bool reboot=await RunSelected(fresh,cancellation.Token,entry=>Task.Run(()=>engine.Install(entry)),entry=>
                    {
                        heading.Text="Установка "+(done+1)+" из "+fresh.Count;
                        Note(entry.Source+"   ·   "+entry.Title);
                    },entry=>
                    {
                        ++done;
                        Note("Готово    ·    "+entry.Title);
                    });
                    if(reboot)
                    {
                        code=3010;
                        Finish("Требуется перезагрузка","Очередь остановлена. Результат текущего пакета ещё не подтверждён. Перезагрузите компьютер и повторите поиск.");
                        return;
                    }
                }
                code=0; Finish("Установка завершена","Обработано пакетов — "+done+". Закройте окно, чтобы обновить список драйверов.");
            }
            catch(OperationCanceledException)
            {
                code=approved ? 2 : 1;
                Finish("Очередь остановлена","Завершено — "+done+" из "+ids.Length+". Следующие пакеты не запускались.");
            }
            catch(Exception ex)
            {
                code=2; Note(ex.Message);
                Finish("Очередь остановлена","Завершено — "+done+" из "+ids.Length+". Проверьте сообщение ниже перед повторной попыткой.");
            }
        }

        public static int Start(Application app,string[] ids)
        {
            var v=new QueueView("Проверка выбранных пакетов");
            v.window.Loaded+=(s,e)=>v.Run(ids);
            app.Run(v.window);
            v.cancellation.Dispose();
            return v.code;
        }
    }
}
