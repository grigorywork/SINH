using Sinh.Settings;
using System.ComponentModel;
using Avalonia.Controls.Templates;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Styling;
using System.Windows.Input;
using Sinh.Core;

namespace Sinh.App;

public sealed partial class MainWindow : Shell
{
    internal MainViewModel Model { get; }
    internal readonly SyncCoordinator Coordinator;
    private readonly BackgroundScheduler scheduler;
    private ListBox? list;
    private TextBlock status = null!, details = null!;
    private Button copyError = null!, sync = null!, pause = null!, eject = null!;
    private ProgressBar progress = null!;
    private Control active = null!;
    private bool closing, ready, queued;
    private readonly Task startup;
    internal MainWindow(MainViewModel model) : base("SITHI",908,620,true)
    {
        Model=model; DataContext=model;
        Coordinator=new(model);
        startup=Task.Run(async () =>
        {
            var executor = new SyncExecutor(new StateStore(App.DataDirectory));
            await executor.RecoverAsync(contextAvailable:j=>LinuxVolumes.CanRecover(j,model.Store.Current.Pairs));
            await executor.PruneCompletedLogsAsync(model.Store.Current.LogDays);
            if(executor.RecoveryWarnings.Count>0) DesktopUi.Post(()=>model.Status=executor.RecoveryWarnings[0]);
        });
        scheduler=new(model.Store,scheduled=>Dispatcher.UIThread.InvokeAsync(()=>Coordinator.RunAutomaticAsync(scheduled)),
            ()=>!Volatile.Read(ref ready) || model.Busy || model.BatchActive || model.DialogOpen,power:App.Events);
        App.Events.MountChanged+=MountChanged;
        model.PropertyChanged+=ModelChanged;
        model.List.Changed+=QueueRebuild;
        Rebuild();
        Body.IsEnabled=false;
        Opened += FinishStartup;
        async void FinishStartup(object? sender, EventArgs args)
        {
            Opened -= FinishStartup;
            try { await startup; }
            catch(Exception e) { Model.SetError(e); }
            Body.IsEnabled=true; Volatile.Write(ref ready,true); scheduler.RequestProbe();
        }
        Closing+=CloseRequested;
    }
    private void MountChanged() => scheduler.RequestDeviceProbe(true);
    internal void MinimizeToTray() { if (App.TrayAvailable) Hide(); else WindowState=WindowState.Minimized; }
    private async void CloseRequested(object? sender,WindowClosingEventArgs e)
    {
        if (App.TrayAvailable && !App.Exiting && Model.Store.Current.CloseBehavior==CloseBehavior.Tray)
        { e.Cancel=true; MinimizeToTray(); return; }
        if (closing){e.Cancel=true;return;}
        if (!Model.Busy && !Model.BatchActive && !Model.Store.HasPendingSaves && startup.IsCompleted) return;
        closing=true; e.Cancel=true; Model.RequestStop();
        try
        {
            await Task.WhenAll(Model.BatchCompletion,Coordinator.Completion,Model.Store.FlushAsync(),startup);
            Dispatcher.UIThread.Post(()=>{ closing=false; Close(); });
        }
        catch(Exception ex) { closing=false; Model.SetError(ex); }
    }
    internal void DisposeResources()
    {
        App.Events.MountChanged-=MountChanged;
        scheduler.Dispose(); Coordinator.Dispose(); Model.Dispose();
    }
    private void ModelChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(Model.HasPairs) or nameof(Model.HasResult)) QueueRebuild();
        else if(e.PropertyName == nameof(Model.Selected) && list != null && !ReferenceEquals(list.SelectedItem,Model.Selected))
            list.SelectedItem=Model.Selected;
        if(e.PropertyName is nameof(Model.Selected) or nameof(Model.SyncCaption)) UpdateActions();
        if(e.PropertyName == nameof(Model.CanEject) && eject!=null) eject.IsEnabled=Model.CanEject;
        if(e.PropertyName is nameof(Model.Busy) or nameof(Model.Status) or nameof(Model.HasError) or nameof(Model.ProgressInfo)) UpdateStatus();
    }
    private void QueueRebuild()
    {
        if (queued) return;
        queued=true;
        Dispatcher.UIThread.Post(()=>{queued=false;Rebuild();});
    }
    internal void Rebuild()
    {
        ApplyFrame();
        list=null; sync=null!; eject=null!;
        Control page=Model.HasResult?Summary():Model.HasPairs?PairList():Welcome();
        progress=new ProgressBar { Height=4,Foreground=Accent,Background=Line,Maximum=100 };
        details=Text("",13,Muted);
        active=Stack(5,progress,details);
        status=Text("",14,Muted);
        copyError=Btn("Скопировать ошибку",MaterialIconKind.ContentCopy,glyph:true,flat:true);
        copyError.Command=Model.CopyError;
        var signature=Signature.Button(this);
        signature.Padding=new Thickness(5,2);
        var footer=GridOf("28,*,Auto,Auto",UI.Icon(MaterialIconKind.InformationOutline,18,Muted),status,copyError,signature);
        footer.Margin=new Thickness(0,8,0,0);
        Body.Child=Lines("*,Auto,Auto",page,active,footer);
        UpdateStatus(); UpdateActions();
        if(Model.HasResult) Reveal(page);
    }
    private void UpdateStatus()
    {
        if(status==null) return;
        status.Text=Model.Status;
        ToolTip.SetTip(status,Model.Status);
        status.Foreground=Model.HasError?Warn:Muted;
        copyError.IsVisible=Model.HasError;
        active.IsVisible=Model.Busy;
        if(Model.Busy){progress.Value=Model.ProgressValue;details.Text=Model.ProgressInfo;}
    }
    private void UpdateActions()
    {
        if(sync==null) return;
        sync.Content=Row(8,UI.Icon(MaterialIconKind.Sync,20,AccentInk),Text(Model.SyncCaption,14,AccentInk,true));
        Hint(sync,Model.SyncCaption);
        var paused=Model.Selected?.Pair.Paused==true;
        pause.Content=UI.Icon(paused?MaterialIconKind.Play:MaterialIconKind.Pause);
        Hint(pause,T(paused?"Продолжить":"Пауза"));
    }

    private Control Welcome()
    {
        var devices=Row(30,Device(false,62),UI.Icon(MaterialIconKind.SwapHorizontal,34,UI.Focus),Device(true,62));
        devices.Margin=new(0,0,0,14);
        var add=Btn("Добавить пару",MaterialIconKind.FolderPlusOutline,primary:true);
        add.Command=Model.Add; add.Padding=new(22,10);add.Margin=new(0,12,0,0);
        return Center(devices,Text(T("Свяжите две папки"),27,Ink,true),
            Text(T("Выберите папку на компьютере и папку на флешке."),16,Muted),
            Text(T("Первую синхронизацию вы запустите сами."),16,Muted),add);
    }
    private static Control Center(params Control[] controls)
    {
        var center = Stack(9,controls);
        foreach (var control in controls) control.HorizontalAlignment=HorizontalAlignment.Center;
        center.VerticalAlignment=VerticalAlignment.Center;
        return Scroll(center);
    }

    private Control Summary()
    {
        Control Count(int value,string label) => Stack(4,new TextBlock {Text=value.ToString(),FontSize=23,FontWeight=FontWeight.Bold,
            HorizontalAlignment=HorizontalAlignment.Center},Text(T(label),14,Muted));
        var back=Btn("К списку пар",click:Model.DismissResult);
        eject=Btn("Извлечь USB",MaterialIconKind.Eject,()=>Eject(null),primary:true);
        eject.IsEnabled=Model.CanEject;
        var more=Btn("Скопировать список передачи",MaterialIconKind.DotsHorizontal,glyph:true);
        OnClick(more,async ()=>
        {
            var reports = new List<string>();
            foreach(var r in Model.Receipts.ToArray())
            {
                var report=await Coordinator.LoadTransferAsync(r.PairId);
                if(report==null || report.CompletedAt!=r.CompletedAt){Model.Status="Списка передачи пока нет.";return;}
                reports.Add(FormatTransfer(r.Name,report));
            }
            if(reports.Count>0) await DesktopUi.Copy(string.Join("\n\n",reports));
            Model.Status=reports.Count>0?"Список передачи скопирован.":"Списка передачи пока нет.";
        });
        return Center(UI.Icon(MaterialIconKind.CheckCircleOutline,64,Good),Text(T("Всё синхронизировано"),27,Ink,true),
            Text(Model.ResultCaption,14,Muted),Row(42,Count(Model.AddedFiles,"Добавлено"), Count(Model.UpdatedFiles,"Обновлено"),
            Count(Model.DeletedItems,"Удалено")),Row(10,back,eject,more));
    }

    private Control PairList()
    {
        Button Action(string text,MaterialIconKind kind,ICommand command,bool glyph=true)
        {
            var b=Btn(text,kind,glyph:glyph); b.Command=command; return b;
        }
        var view = Action(Model.List.Caption,MaterialIconKind.ViewListOutline,Model.ToggleView,false);
        var group = Action("Группы",MaterialIconKind.FolderMultipleOutline,Model.ToggleGrouping);
        if(Model.List.Grouped) group.Background=Selection;
        var toolbar=GridOf("*,Auto",Text(T("Пары папок"),22,Ink,true),Row(10,view,group,Action("Добавить пару",MaterialIconKind.FolderPlusOutline,Model.Add)));
        toolbar.Margin=new(0,0,0,16);
        list=new ListBox { ItemsSource=Model.List.Items(), Background=Brushes.Transparent, BorderThickness=new(0),
            ItemTemplate=new FuncDataTemplate<object>((o,_)=>o is PairViewModel row?PairRow(row):Header((FolderGroup)o)), Padding=new(0) };
        list.Styles.Add(new Style(s=>s.OfType<ListBoxItem>()) { Setters =
            { new Setter(ListBoxItem.PaddingProperty,new Thickness(5,0)),new Setter(ListBoxItem.HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch),
              new Setter(ListBoxItem.MarginProperty,new Thickness(0)),new Setter(ListBoxItem.CornerRadiusProperty,new CornerRadius(7)) } });
        list.Styles.Add(new Style(s=>s.OfType<ListBoxItem>().Class(":selected").Template().OfType<ContentPresenter>())
        {
            Setters = { new Setter(ContentPresenter.BackgroundProperty,Selection), new Setter(ContentPresenter.BorderBrushProperty,Accent),
                new Setter(ContentPresenter.BorderThicknessProperty,new Thickness(1)) }
        });
        list.SelectedItem=Model.Selected;
        var current=list;
        list.SelectionChanged+=(_,_)=>{ if(current==list && current.SelectedItem is PairViewModel row) Model.Selected=row; };
        sync=Btn("",primary:true);sync.Command=Model.Sync;
        pause=Action("Пауза",MaterialIconKind.Pause,Model.Pause);
        eject=Btn("Извлечь USB",MaterialIconKind.Eject,()=>Eject(null));
        eject.IsEnabled=Model.CanEject;
        var actions=GridOf("*,Auto",Wrap(sync,Action("Сравнить",MaterialIconKind.Compare,Model.Compare),pause,
            Action("Остановить",MaterialIconKind.Stop,Model.Stop),Action("Изменить",MaterialIconKind.PencilOutline,Model.Edit),
            Action("История и восстановление",MaterialIconKind.History,Model.History),Action("Удалить пару",MaterialIconKind.DeleteOutline,Model.Remove)),eject);
        actions.Margin=new(0,16,0,0);
        eject.VerticalAlignment=VerticalAlignment.Top;
        return Lines("Auto,*,Auto",toolbar,Card(list,5),actions);
    }
    private Control Header(FolderGroup group)
    {
        var b=Btn(group.Path,flat:true);
        b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        var label=Text(group.Summary,14,Muted);
        b.Content=GridOf("32,*,Auto,28",Device(true,20),Text(group.Path,14,Ink,true),label,
            UI.Icon(group.Expanded?MaterialIconKind.ChevronUp:MaterialIconKind.ChevronDown,20,Muted));
        b.Click+=(_,_)=>{group.Expanded=!group.Expanded;QueueRebuild();};
        Observe(b,group,()=>label.Text=group.Summary);
        return b;
    }
    private static void Observe(Control control,INotifyPropertyChanged value,Action update)
    {
        void Changed(object? sender,PropertyChangedEventArgs args) => update();
        control.AttachedToVisualTree+=(_,_)=>{ value.PropertyChanged+=Changed; update(); };
        control.DetachedFromVisualTree+=(_,_)=>value.PropertyChanged-=Changed;
    }
    private Control PairRow(PairViewModel row)
    {
        var check=Hint(new CheckBox { VerticalAlignment=VerticalAlignment.Center,MinWidth=40,MinHeight=40 },row.Name);
        check.Click+=(_,_)=>{check.IsChecked=row.Included; row.Toggle.Execute(null);};
        var dots=Btn("Действия пары",MaterialIconKind.DotsHorizontal,glyph:true,flat:true);
        dots.Click+=(_,_)=>{ Model.Selected=row; PairMenu(dots,row); };
        var name=Text(row.Name,Model.List.Mini?14:16,Ink,true);
        var sizes=Text("",13,Muted);
        var from=Text("",14,Muted);
        var to=Text("",14);
        var last=Text(row.Last,13,Muted);
        var state=Text("");
        var mark=UI.Icon(MaterialIconKind.CheckCircleOutline,17);
        var stateBox=GridOf("24,*",mark,state);
        Control content = Model.List.Mini ? GridOf("42,*,Auto,156,42",check,name,sizes,stateBox,dots) :
            Model.List.Compact ? GridOf("42,*,40,*,166,42",check,Stack(4,name,from),UI.Icon(row.Pair.Mode==Sinh.Settings.SyncMode.TwoWay?MaterialIconKind.SwapHorizontal:MaterialIconKind.ArrowRight,22),
                Stack(4,to,Text(row.ModeCaption,13,Muted),sizes),Stack(4,stateBox,last),dots) :
                GridOf("42,*,198,42",check,Stack(5,name,Text(row.Mode,14,Muted),from,UI.Icon(row.Pair.Mode==Sinh.Settings.SyncMode.TwoWay?MaterialIconKind.SwapVertical:MaterialIconKind.ArrowDown,18),to,sizes),Stack(6,stateBox,last),dots);
        if(!Model.List.Compact) from.TextWrapping=to.TextWrapping=TextWrapping.Wrap;
        var surface=new Border {Child=content,Padding=new(4,Model.List.Mini?0:10),BorderBrush=Line,BorderThickness=new(0,0,0,1)};
        surface.DoubleTapped+=(_,e)=>{if(e.Source==name){Model.Selected=row;Model.Edit.Execute(null);}};
        Observe(surface,row,()=>
        {
            name.Text=row.Name;check.IsChecked=row.Included; sizes.Text=row.Sizes;sizes.IsVisible=sizes.Text.Length>0;
            from.Text=Model.List.Compact?row.SourceLabel:row.SourcePath;
            to.Text=Model.List.Compact?row.DestinationLabel:row.DestinationPath;
            ToolTip.SetTip(surface,row.Details);
            state.Text=row.Status;last.Text=row.Last;ToolTip.SetTip(state,row.Status);
            (mark.Kind,mark.Foreground)= row.StatusKind switch
            {
                "Done" => (MaterialIconKind.CheckCircleOutline,Good),
                "Paused" => (MaterialIconKind.PauseCircleOutline,Muted),
                "Error" => (MaterialIconKind.AlertOutline,Warn),
                "Working" => (MaterialIconKind.Sync,Accent),
                "Changes" => (MaterialIconKind.FileEditOutline,Accent),
                _ => (MaterialIconKind.PlayCircleOutline,Muted)
            };
            state.Foreground=mark.Foreground;
        });
        return surface;
    }
    private void PairMenu(Button anchor,PairViewModel row)
    {
        var menu=new ContextMenu();
        void Item(string label,MaterialIconKind kind,Func<Task> run) =>
            menu.Items.Add(new MenuItem {Header=T(label),Icon=UI.Icon(kind),Command=new AsyncCommand(run,()=>Model.CanEditPairOptions)});
        Item("Типы файлов…",row.Pair.IncludedExtensions.Count==0?MaterialIconKind.FilterOutline:MaterialIconKind.Filter,()=>Model.EditFileTypesAsync(row));
        Item("Скопировать список передачи",MaterialIconKind.ClipboardOutline,async ()=>
        {
            var report=await Coordinator.LoadTransferAsync(row.Pair.Id);
            if(report==null){ Model.Status="Списка передачи пока нет."; return; }
            await DesktopUi.Copy(await Task.Run(()=>FormatTransfer(row.Name,report)));
            Model.Status="Список передачи скопирован.";
        });
        Item("Сравнить и проверить место",MaterialIconKind.Harddisk,async ()=>{ if(Model.RunPair!=null) await Model.RunPair(row,false); });
        Item("Восстановление после зеркала",MaterialIconKind.History,async ()=>
        {
            var mirror=await Coordinator.LoadMirrorAsync(row.Pair.Id);
            if(mirror==null) Model.Status="Запуска зеркала для восстановления пока нет.";
            else await Model.OpenMirrorHistory(row,mirror);
        });
        Item("Безопасно извлечь USB",MaterialIconKind.Eject,()=>EjectAsync(row.Pair));
        menu.Open(anchor);
    }
    internal void Eject(FolderPair? selected) => new AsyncCommand(()=>EjectAsync(selected)).Execute(null);
    private Task EjectAsync(FolderPair? selected) => Model.RunPairOptionAsync(async ()=>
    {
        var targets=await Task.Run(()=>SafeEject.ConnectedTargets(selected==null?Model.Store.Current.Pairs:[selected]));
        if (targets.Length==0) throw new IOException(T("Настроенный носитель отключён."));
        var target=await DesktopUi.PickDrive(this,targets);
        if(target==null) return;
        var success=await scheduler.EjectWithWatchersReleasedAsync([target.Root],()=>Task.Run(()=>SafeEject.Eject(target)));
        Model.Status=success?"Носитель можно безопасно извлечь.":L("Дождитесь извлечения системой.","Wait for the system to eject the drive.");
        DesktopUi.Notify("SITHI", Model.Status, "success");
    });
}
