using Avalonia.Controls.Templates;
using Avalonia.Input;
using Sinh.Core;
using Sinh.Settings;

namespace Sinh.App;

internal class Dialog : Shell
{
    private bool saving;
    internal Dialog(string title,int width=680,int height=540) : base(title,width,height)
    {
        Closing+=(_,e)=>{if(saving)e.Cancel=true;};
    }
    internal void Fill(Control main,params Control[] actions)
    {
        var buttons=Row(10,actions);
        buttons.HorizontalAlignment=HorizontalAlignment.Right;
        buttons.Margin=new(0,14,0,0);
        Body.Child=Lines("*,Auto",main,buttons);
    }
    internal Button Cancel(string label="Отмена")
    {
        var cancel=Btn(label,click:Close);
        Opened+=(_,_)=>cancel.Focus();
        return cancel;
    }
    internal void Save(Button button,Func<Task> save)
    {
        button.Click+=async (_,_) =>
        {
            if(saving) return;
            saving=true; Body.IsEnabled=false;
            try { await save(); saving=false; Close(true); }
            catch(Exception e)
            {
                saving=false; Body.IsEnabled=true;
                await DesktopUi.Message(this,T("Ошибка"),Localizer.Error(e));
            }
        };
    }
}

internal static partial class DesktopUi
{
    internal static void Post(Action action) => Dispatcher.UIThread.Post(action);
    internal static void ShowMain()
    {
        if (!App.Main.IsVisible) App.Main.Show();
        if (App.Main.WindowState==WindowState.Minimized) App.Main.WindowState=WindowState.Normal;
        App.Main.Activate();
    }
    internal static void Error(Exception e)
    {
        App.Main.Model.SetError(e);
        if (App.Main.IsVisible)
        {
            var owner = App.Main.OwnedWindows.LastOrDefault(w=>w.IsVisible) ?? App.Main;
            _ = Message(owner,T("Ошибка"),Localizer.Error(e));
        }
    }
    internal static void Notify(string title,string body,string kind)
    {
        var s=App.SettingsStore.Current;
        if (kind switch {"success"=>s.NotifySuccess,"error"=>s.NotifyError,"conflict"=>s.NotifyConflict,_=>true})
            _=LinuxDesktop.Notify(T(title),T(body));
    }
    internal static Task Copy(string text) => App.Main.Clipboard?.SetTextAsync(text) ??
        Task.FromException(new IOException(L("Буфер обмена недоступен.","Clipboard unavailable.")));

    internal static Task<bool> Message(Window owner,string title,string text,string? accept=null)
    {
        var dialog=new Dialog(title,570,360);
        var ok=dialog.Cancel(accept==null?"OK":"Отмена");
        var content=Scroll(Stack(14,UI.Icon(accept==null?MaterialIconKind.InformationOutline:MaterialIconKind.AlertOutline,34,accept==null?Accent:Warn),
            Text(text,16,Ink,false,true)));
        if(accept==null) dialog.Fill(content,ok);
        else dialog.Fill(content,ok,Btn(accept,click:()=>dialog.Close(true),primary:true));
        return dialog.ShowDialog<bool>(owner);
    }
    internal static Task Settings(SettingsStore store,Func<bool> canEdit) =>
        new SettingsDialog(store,canEdit).ShowDialog(App.Main);
    internal static async Task Edit(SettingsStore store,FolderPair? pair) => await Edit(App.Main,store,pair);
    internal static async Task Edit(Window owner,SettingsStore store,FolderPair? pair)
    {
        var initial=pair==null?null:await Task.Run(()=>LinuxVolumes.Resolve(pair)??pair);
        await new EditorDialog(store,initial).ShowDialog(owner);
    }
    internal static Task Remove(SettingsStore store,FolderPair pair)=>Remove(App.Main,store,pair);
    internal static async Task Remove(Window owner,SettingsStore store,FolderPair pair)
    {
        if(await Message(owner,"Удалить пару",Format("RemoveProfile",pair.Name,pair.Source,pair.Destination),"Удалить из списка"))
            await store.RemovePairsAsync([pair.Id]);
    }
    internal static async Task<LinuxVolumes.Mount?> PickDrive(Window owner,LinuxVolumes.Mount[] targets)
    {
        var d=new Dialog("Безопасно извлечь USB",560,390);
        var panel=Stack(10);
        foreach (var target in targets) panel.Children.Add(Btn(target.Root,MaterialIconKind.Eject,()=>d.Close(target)));
        d.Fill(Scroll(panel),d.Cancel());
        return await d.ShowDialog<LinuxVolumes.Mount?>(owner);
    }
    internal static Task<IReadOnlyList<string>?> Types(IReadOnlyList<string> current)
    {
        var d=new Dialog("Типы файлов",520,525);
        var panel=Stack(6,Text(T("Отметьте нужные типы. Пустой выбор — все файлы."),15,Muted,false,true));
        var remaining=current.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var options=new List<(CheckBox Box,string[] Extensions)>();
        foreach(var (name,values) in new[]{("Excel",".xls .xlsx .xlsm .xlsb"),("Word",".doc .docx .docm .rtf"),("PDF",".pdf"),("DWG",".dwg")})
        {
            var extensions=values.Split(' ');
            var box=Check(name,extensions.All(remaining.Contains));
            if(box.IsChecked==true) remaining.ExceptWith(extensions);
            panel.Children.Add(box);options.Add((box,extensions));
        }
        var extra=EntryBox(string.Join(", ",remaining),"Другие расширения");
        panel.Children.Add(Labelled("Другие расширения",extra));
        var save=Btn("Сохранить",MaterialIconKind.Check,primary:true);
        OnClick(save,()=>
        {
            var choice=FileTypeFilter.Normalize(options.Where(x=>x.Box.IsChecked==true).SelectMany(x=>x.Extensions)
                .Concat((extra.Text??"").Split([',',';',' ','\n','\t'],StringSplitOptions.RemoveEmptyEntries)));
            d.Close(choice);
            return Task.CompletedTask;
        });
        d.Fill(Scroll(panel),d.Cancel(),save);
        return d.ShowDialog<IReadOnlyList<string>?>(App.Main);
    }

    private static async Task<TValue> Show<TValue>(Dialog dialog,CancellationToken token)
    {
        using var cancel=token.Register(()=>Post(()=>{if(dialog.IsVisible)dialog.Close();}));
        token.ThrowIfCancellationRequested();
        var result=await dialog.ShowDialog<TValue>(App.Main);
        token.ThrowIfCancellationRequested();
        return result;
    }
    internal static Task<bool?> Direction(string a,string b,UsbSide? side,CancellationToken token)
    {
        var d=new Dialog(L("Выбрать направление","Choose direction"),720,540);
        Button Choice(bool reverse)
        {
            var usb=side==(reverse?UsbSide.Destination:UsbSide.Source);
            var name=side==null?(reverse?"Копировать из B · B → A":"Копировать из A · A → B"):
                usb?"С флешки на компьютер":"С компьютера на флешку";
            var choice=Btn(name,click:()=>d.Close((bool?)reverse));
            var paths=reverse?b+"   →   "+a:a+"   →   "+b;
            choice.HorizontalAlignment=HorizontalAlignment.Stretch;choice.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            choice.Background=PanelFill;choice.MinHeight=88;choice.Padding=new(16,12);
            choice.Content=GridOf("58,*,26",side==null?UI.Icon(MaterialIconKind.FolderOutline,26):Device(usb,26),
                Stack(6,Text(side==null ? L(reverse?"Копировать из B в A":"Копировать из A в B",
                    reverse?"Copy from B to A":"Copy from A to B") : T(name),17,Ink,true,true),
                    GridOf("*,38,*",Text(reverse?b:a,14,Muted,false,true),UI.Icon(MaterialIconKind.ArrowRight,18),Text(reverse?a:b,14,Muted,false,true))),UI.Icon(MaterialIconKind.ChevronRight));
            return Hint(choice,T(name)+"\n"+paths);
        }
        var title=side switch {UsbSide.Source=>"На компьютере изменились файлы",UsbSide.Destination=>"На флешке изменились файлы",_=>"Изменилась папка B"};
        d.Fill(Scroll(Stack(16,GridOf("36,*",UI.Icon(MaterialIconKind.FileEditOutline,26,Warn),Text(T(title),22,Ink,true,true)),
            Text(T("Из какой папки взять файлы для обновления?"),16,Muted,false,true),Choice(true),Choice(false))),d.Cancel("Решить позже"));
        return Show<bool?>(d,token);
    }

    internal static async Task<bool> Plan(SyncPlan plan,bool apply,string a,string b,IReadOnlyList<SpaceEstimate> space,CancellationToken token)
    {
        var d=new Dialog(L("План изменений","Change plan"),990,680) {MinWidth=650};
        var (deletes,bytes,skipped) = await Task.Run(()=>(plan.Deletes,plan.CopyBytes,plan.SkippedPaths),token);
        var text=Format("PlanSummary",plan.Operations.Count,deletes,FileSize(bytes),plan.Conflicts.Count,a,b,FileSize(plan.SourceBytes),FileSize(plan.DestinationBytes));
        var top=Stack(8);
        if(apply && deletes>0) top.Children.Add(Text(Format("ConfirmPlanDeletions",deletes),18,Warn,true,true));
        top.Children.Add(Text(text,14,Muted,false,true));
        foreach(var estimate in space)
        {
            var root=estimate.Root==plan.Source.Root?a:b;
            top.Children.Add(Text(estimate.Available is {} free && estimate.Remaining is {} left?
                Format("PlanSpace",root,FileSize(free),FileSize(estimate.PeakBytes),FileSize(Math.Max(0,left))):
                Format("PlanSpaceUnknown",root,FileSize(estimate.PeakBytes)),14,estimate.Fits==false?Warn:Muted,false,true));
        }
        var operations=new ListBox { ItemsSource=plan.Operations, Background=Brushes.Transparent,ItemTemplate=
            new FuncDataTemplate<Operation>((op,_)=>Hint(GridOf("145,*,112,180",Text(T(op.Action),14,op.Kind is OperationKind.DeleteDirectory or OperationKind.DeleteFile ? Warn:Ink),
                Text(op.RelativePath),Text(FileSize(op.DisplayBytes)),Text(op.Root,14,Muted)),op.Path)) };
        var tabs=new TabControl();
        tabs.Items.Add(new TabItem { Header=T("Операции"),Content=operations });
        if(skipped.Count>0) tabs.Items.Add(new TabItem {Header=T("Пропущены: исключения и ссылки"),Content=new ListBox {ItemsSource=skipped}});
        if(plan.Conflicts.Count>0) tabs.Items.Add(new TabItem {Header=T("Конфликты"),Content=new ListBox {ItemsSource=plan.Conflicts,
            ItemTemplate=new FuncDataTemplate<Conflict>((c,_)=>Text(c.RelativePath+" · "+T(c.Resolution),14,Warn,false,true))}});
        var summary=Scroll(top);summary.MaxHeight=185;summary.Margin=new(0,0,0,14);
        var body=Lines("Auto,*",summary,Card(tabs,7));
        var cancel=d.Cancel(apply?"Отмена":"Закрыть");
        if(apply)
        {
            var confirm=Btn(deletes>0?"Применить с удалениями":"Применить этот план",deletes>0?MaterialIconKind.AlertOutline:MaterialIconKind.Check,
                ()=>d.Close(true),primary:deletes==0);
            if(deletes>0) confirm.BorderBrush=Warn;
            d.Fill(body,cancel,confirm);
        }
        else d.Fill(body,cancel);
        return await Show<bool>(d,token);
    }

    internal static async Task History(FolderPair pair,long limit,MirrorRun? run=null,Window? owner=null)
    {
        var history=new HistoryStore(App.DataDirectory);
        var d=new Dialog("История и восстановление",860,610);
        var usage=Text("",14,Muted);
        var rows=new ListBox { Background=PanelFill,ItemTemplate=new FuncDataTemplate<HistoryEntry>((e,_)=>
            Hint(GridOf("*,130,180",Text(e.Version.RelativePath),Text(FileSize(e.Version.Length)),Text(e.CreatedAt.ToLocalTime().ToString("g"),14,Muted)),e.OriginalPath))};
        var restore=Btn("Восстановить",MaterialIconKind.Restore);
        var delete=Btn("Удалить",MaterialIconKind.DeleteOutline);
        async Task Reload()
        {
            var (items,capacity)=await Task.Run(async ()=>(await history.ListAsync(pair.Id,runId:run?.RunId),history.GetCapacity(limit)));
            rows.ItemsSource=items;
            usage.Text=Format("HistoryUsage",FileSize(capacity.UsedBytes),FileSize(limit))+" · "+items.Count;
            usage.Foreground=capacity.NearLimit?Warn:Muted;
        }
        async Task Change(bool remove)
        {
            if(rows.SelectedItem is not HistoryEntry entry) return;
            var target=remove?null:await Task.Run(()=>HistoryTarget.Resolve(entry,pair));
            var title=remove?L("Удалить версию","Delete version"):T("Восстановить");
            if(!await Message(d,title,(target?.DisplayPath??entry.OriginalPath)+"\n"+entry.CreatedAt.ToLocalTime().ToString("g"),title)) return;
            d.IsEnabled=false;
            try
            {
                if(remove) await history.DeleteAsync(entry);
                else await Task.Run(()=>history.RestoreAsync(target!.Entry,[target.Root],limit,contextAvailable:target.Available));
                await Reload();
            }
            finally {d.IsEnabled=true;}
        }
        OnClick(restore,()=>Change(false));OnClick(delete,()=>Change(true));
        var title=run==null?Format("HistoryIntro",pair.Name):Format("MirrorHistoryIntro",pair.Name,run.CompletedAt.ToLocalTime().ToString("g"));
        d.Fill(Lines("Auto,40,*",Text(title,17,Ink,true,true),usage,rows),delete,restore,d.Cancel("Закрыть"));
        await Reload(); await d.ShowDialog(owner??App.Main);
    }
}
