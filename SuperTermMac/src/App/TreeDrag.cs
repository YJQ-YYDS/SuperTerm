
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace SuperTerm;

internal sealed partial class MainWindow
{
    private LocalDrag<SessionTreeDrag> sessionTreeDrag;
    private sealed record SessionTreeDrag(object Value);

    private void BindSessionDrag(TreeViewItem node)
    {
        var content = (Control)node.Header;
        node.Header = null;
        var header = new Border { Child = content, Background = Brushes.Transparent,
            MinHeight = 22, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        node.Header = header;
        var item = new SessionTreeDrag(node.Tag);
        sessionTreeDrag.BindSource(header, item, captureOnPress: true);
        sessionTreeDrag.BindTarget(header, (source, _) => !Equals(source.Value, item.Value) && string.IsNullOrWhiteSpace(sessionSearch.Text),
            (source, point) => MoveSessionTreeEntry(source.Value, item.Value, point.Y / Math.Max(1, header.Bounds.Height)));
    }

    private void MoveSessionTreeEntry(object source, object target, double position)
    {
        if (!string.IsNullOrWhiteSpace(sessionSearch.Text)) return;
        store.Update(catalog =>
        {
            string folder = target switch
            {
                string path => path,
                SessionProfile profile => profile.Folder ?? "",
                _ => ""
            };
            bool into = target is string && position is >= 0.25 and <= 0.75;
            bool after = position > 0.5;
            if (source is SessionProfile session)
            {
                if (target is string anchor && !into)
                    catalog.MoveSession(session.Id, SessionCatalog.Parent(anchor), null, true);
                else catalog.MoveSession(session.Id, folder, (target as SessionProfile)?.Id, after);
            }
            else if (source is string path)
            {
                if (target is string anchor)
                    catalog.MoveFolder(path, into ? anchor : SessionCatalog.Parent(anchor), into ? null : anchor, after);
                else catalog.MoveFolder(path, folder, null, true);
            }
        });
        RefreshSessions();
    }
}

