using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private void RenameProject() => AskValue(Local("重命名项目", "Rename project"), document.ProjectName, name =>
    {
        EnsureApplied();
        if (name == document.ProjectName) return;
        if (HasWriterLease) _ = RenameLiveProject(name);
        else
        {
            Change(() => document.RenameCopy(name));
            Title = $"{name} — Oak";
        }
    });

    // Library names belong to the row, independently of the OVE snapshot.
    // Flush earlier edits before comparing the revision under the writer lease.
    private async Task RenameLiveProject(string name)
    {
        var owner = writerSession;
        var previous = document.ProjectName;
        if (targetLibrary is not { } target || !HasWriterLease) return;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (pendingCommit != null && !await pendingCommit || owner != writerSession) return;
            await ApplyRow(target, "rename-live", liveRevision.Uuid, null, name, previous, liveRevision, owner);
            if (owner != writerSession || windowClosed) return;
            document.AcknowledgeLibraryName(name);
            Title = $"{name} — Oak";
            DrawBrowser();
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private void RenameSequence(Sequence seq) => AskValue(Local("重命名序列", "Rename sequence"), seq.Name,
        name => { if (name != seq.Name) Change(() => document.Apply(seq with { Name = name })); });

    // Edit by persistent sequence id. Opening this dialog must not switch the active timeline.
    private void EditSequenceProperties(Sequence seq, Window? owner = null, Action<Sequence>? refresh = null)
    {
        EnsureApplied();
        transport.Stop();
        var name = new TextBox { Text = seq.Name, Name = "sequence-name" };
        TextBox Number(long value) => new() { Text = value.ToString(), Width = 156 };
        var w = Number(seq.Width);
        var h = Number(seq.Height);
        var n = Number(seq.FrameRate.Numerator);
        var d = Number(seq.FrameRate.Denominator);
        var fields = new CheckBox { Content = Local("隔行扫描", "Interlaced"), IsChecked = seq.Interlaced };
        var error = new TextBlock { Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var ok = new Button { Content = Local("确定", "OK"), IsDefault = true };
        var cancel = new Button { Content = Local("取消", "Cancel"), IsCancel = true };
        var buttons = Row(cancel, ok);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var dialog = new Window { Title = Local("序列属性", "Sequence properties"), Width = 440, MinWidth = 410,
            SizeToContent = SizeToContent.Height, Background = Panels.Surface,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(20), Spacing = 12, Children = {
                Field(Labels.Name, name),
                Row(Field(Local("宽度", "Width"), w), Field(Local("高度", "Height"), h)),
                Row(Field(Local("帧率分子", "FPS numerator"), n), Field(Local("帧率分母", "FPS denominator"), d)),
                fields, error, buttons } } };
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) =>
        {
            try
            {
                var label = name.Text?.Trim();
                ArgumentException.ThrowIfNullOrWhiteSpace(label);
                var updated = new Sequence(seq.Id, label, int.Parse(w.Text!), int.Parse(h.Text!),
                    new Rational(int.Parse(n.Text!), int.Parse(d.Text!)), fields.IsChecked == true);
                if (updated != seq) Change(() => document.Apply(updated));
                dialog.Close();
                refresh?.Invoke(updated);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        _ = dialog.ShowDialog(owner ?? this);
    }
}
