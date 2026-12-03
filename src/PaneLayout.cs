using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace SuperTerm
{
    internal enum PaneArrangement { Single, SideBySide, Stacked, Grid }

    internal sealed class PaneLayout : Panel
    {
        public const int MaxPanes = 8;
        private Node root;
        private Panel[] tiles = new Panel[0];
        private PaneArrangement tileArrangement;
        private Panel tabStrip;
        private bool updatingLayout;
        public Panel ActivePane { get; private set; }
        public IEnumerable<Panel> Panes { get { return Leaves(root); } }
        public int PaneCount { get { return Panes.Count(); } }

        public PaneLayout()
        {
            BackColor = Ui.Line;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public bool ActivatePane(Panel pane)
        {
            if (pane == ActivePane || Find(root, pane) == null) return false;
            ActivePane = pane;
            UpdateLayout();
            return true;
        }

        public void AddPane(Panel pane, Panel beside, bool sideBySide)
        {
            var leaf = new Node { Pane = pane };
            if (root == null) root = leaf;
            else
            {
                var source = Find(root, beside);
                if (source == null) throw new ArgumentException("找不到要拆分的终端。");
                var branch = Branch(new Node { Pane = source.Pane }, leaf, sideBySide, .5);
                root = Replace(root, source, branch);
            }
            ActivePane = pane;
            Controls.Add(pane);
            UpdateLayout();
        }

        public void RemovePane(Panel pane)
        {
            var leaf = Find(root, pane);
            if (leaf == null) return;
            SuspendLayout();
            try
            {
                root = Remove(root, leaf);
                Controls.Remove(pane);
                if (ActivePane == pane) ActivePane = Panes.FirstOrDefault();
            }
            finally { ResumeLayout(false); }
            UpdateLayout();
        }

        public void ArrangePanes(PaneArrangement arrangement)
        {
            var panes = Panes.ToArray();
            Rebuild(panes, arrangement);
        }

        public void SetTiles(Panel[] visible, PaneArrangement arrangement)
        {
            if (arrangement == tileArrangement && tiles.SequenceEqual(visible)) return;
            tiles = visible;
            tileArrangement = arrangement;
            Rebuild(visible, arrangement);
        }

        public void SetTabStrip(Panel strip)
        {
            if (tabStrip == strip) return;
            SuspendLayout();
            try
            {
                if (tabStrip != null) Controls.Remove(tabStrip);
                tabStrip = strip;
                if (tabStrip != null) Controls.Add(tabStrip);
            }
            finally { ResumeLayout(false); }
            UpdateLayout();
        }

        private void Rebuild(Panel[] panes, PaneArrangement arrangement)
        {
            SuspendLayout();
            try
            {
                RemoveDividers(root);
                root = null;
                if (panes.Length == 0) return;
                var nodes = panes.Select(pane => new Node { Pane = pane }).ToArray();
                if (arrangement != PaneArrangement.Grid)
                {
                    root = Balanced(nodes, 0, nodes.Length, arrangement != PaneArrangement.Stacked);
                    return;
                }
                int columns = Math.Min(4, Math.Max(2, (panes.Length + 1) / 2));
                int rows = (panes.Length + columns - 1) / columns;
                var grid = new Node[rows];
                for (int row = 0; row < rows; row++)
                    grid[row] = Balanced(nodes, row * columns, Math.Min(columns, nodes.Length - row * columns), true);
                root = Balanced(grid, 0, rows, false);
            }
            finally
            {
                ResumeLayout(false);
                UpdateLayout();
            }
        }

        private Node Balanced(Node[] nodes, int start, int count, bool sideBySide)
        {
            if (count == 1) return nodes[start];
            int middle = (count + 1) / 2;
            return Branch(Balanced(nodes, start, middle, sideBySide),
                Balanced(nodes, start + middle, count - middle, sideBySide), sideBySide, (double)middle / count);
        }

        private Node Branch(Node first, Node second, bool sideBySide, double fraction)
        {
            var node = new Node { First = first, Second = second, SideBySide = sideBySide, Fraction = fraction };
            var splitter = new Panel { BackColor = Ui.Line, Cursor = sideBySide ? Cursors.VSplit : Cursors.HSplit };
            node.Divider = splitter;
            int grabOffset = 0;
            double? preview = null;
            splitter.MouseEnter += delegate { splitter.BackColor = Ui.Accent; };
            splitter.MouseLeave += delegate { if (!splitter.Capture) splitter.BackColor = Ui.Line; };
            splitter.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                grabOffset = sideBySide ? e.X : e.Y;
                preview = null;
                splitter.Capture = true;
            };
            splitter.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (!splitter.Capture || e.Button != MouseButtons.Left) return;
                Point point = PointToClient(splitter.PointToScreen(e.Location));
                int length = sideBySide ? node.Bounds.Width - splitter.Width : node.Bounds.Height - splitter.Height;
                if (length <= 0) return;
                int position = sideBySide ? point.X - node.Bounds.Left : point.Y - node.Bounds.Top;
                preview = Math.Max(0, Math.Min(1, (double)(position - grabOffset) / length));
                int offset = SplitPosition(node, length, preview.Value);
                SuspendLayout();
                try
                {
                    splitter.Location = sideBySide ? new Point(node.Bounds.Left + offset, node.Bounds.Top)
                        : new Point(node.Bounds.Left, node.Bounds.Top + offset);
                }
                finally { ResumeLayout(false); }
            };
            splitter.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || !splitter.Capture) return;
                if (preview.HasValue) node.Fraction = preview.Value;
                preview = null;
                splitter.Capture = false;
                UpdateLayout();
                Invalidate(true);
            };
            splitter.MouseCaptureChanged += delegate
            {
                if (splitter.Capture) return;
                splitter.BackColor = splitter.ClientRectangle.Contains(splitter.PointToClient(Cursor.Position)) ? Ui.Accent : Ui.Line;
                if (!preview.HasValue) return;
                preview = null;
                UpdateLayout();
            };
            Controls.Add(splitter);
            splitter.BringToFront();
            return node;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            UpdateLayout();
        }

        private void UpdateLayout()
        {
            if (root == null || updatingLayout) return;
            updatingLayout = true;
            SuspendLayout();
            try
            {
                var area = DisplayRectangle;
                int header = tabStrip == null ? 0 : Math.Min(area.Height, tabStrip.Height);
                if (tabStrip != null) tabStrip.SetBounds(area.X, area.Y, area.Width, tabStrip.Height);
                Position(root, new Rectangle(area.X, area.Y + header, area.Width, area.Height - header));
            }
            finally
            {
                ResumeLayout(false);
                updatingLayout = false;
            }
        }

        private void Position(Node node, Rectangle area)
        {
            if (node.Pane != null)
            {
                if (ActivePane != null)
                {
                    bool split = root.Pane == null;
                    node.Pane.Padding = new Padding(split ? 1 : 0);
                    node.Pane.BackColor = node.Pane == ActivePane && split ? Ui.Accent : Ui.Line;
                }
                node.Pane.Bounds = area;
                return;
            }
            node.Bounds = area;
            bool across = node.SideBySide;
            int axis = across ? area.Width : area.Height;
            int divider = Math.Min(Math.Max(3, Font.Height / 3), axis);
            int length = axis - divider;
            int first = SplitPosition(node, length, node.Fraction);
            var before = across ? new Rectangle(area.X, area.Y, first, area.Height) : new Rectangle(area.X, area.Y, area.Width, first);
            var after = across ? new Rectangle(area.X + first + divider, area.Y, length - first, area.Height) :
                new Rectangle(area.X, area.Y + first + divider, area.Width, length - first);
            node.Divider.Bounds = across ? new Rectangle(before.Right, area.Y, divider, area.Height) :
                new Rectangle(area.X, before.Bottom, area.Width, divider);
            Position(node.First, before);
            Position(node.Second, after);
        }

        private int SplitPosition(Node node, int length, double fraction)
        {
            int leftMin = Minimum(node.First, node.SideBySide);
            int rightMin = Minimum(node.Second, node.SideBySide);
            if (leftMin + rightMin > length) return length * leftMin / (leftMin + rightMin);
            return Math.Max(leftMin, Math.Min((int)Math.Round(length * fraction), length - rightMin));
        }

        private int Minimum(Node node, bool across)
        {
            if (node.Pane != null)
            {
                var nested = node.Pane as PaneLayout;
                if (nested != null && nested.root != null)
                    return nested.Minimum(nested.root, across) + (!across && nested.tabStrip != null ? nested.tabStrip.Height : 0);
                if (across)
                {
                    var transfer = node.Pane.Controls.OfType<FileTransferPane>().FirstOrDefault();
                    if (transfer != null) return transfer.MinimumSplitWidth;
                }
                return across ? Font.Height * 5 : Font.Height * 3;
            }
            int first = Minimum(node.First, across), second = Minimum(node.Second, across);
            return node.SideBySide == across ? first + second + Math.Max(3, Font.Height / 3) : Math.Max(first, second);
        }

        private static Node Find(Node node, Panel pane)
        {
            if (node == null || pane == null) return null;
            if (node.Pane != null) return node.Pane == pane ? node : null;
            return Find(node.First, pane) ?? Find(node.Second, pane);
        }

        private static Node Replace(Node node, Node from, Node to)
        {
            if (node == from) return to;
            if (node.Pane == null)
            {
                node.First = Replace(node.First, from, to);
                node.Second = Replace(node.Second, from, to);
            }
            return node;
        }

        private static Node Remove(Node node, Node removed)
        {
            if (node == removed) return null;
            if (node.Pane != null) return node;
            node.First = Remove(node.First, removed);
            node.Second = Remove(node.Second, removed);
            if (node.First != null && node.Second != null) return node;
            node.Divider.Dispose();
            return node.First ?? node.Second;
        }

        private static IEnumerable<Panel> Leaves(Node node)
        {
            if (node == null) yield break;
            if (node.Pane != null) { yield return node.Pane; yield break; }
            foreach (var pane in Leaves(node.First)) yield return pane;
            foreach (var pane in Leaves(node.Second)) yield return pane;
        }

        private static void RemoveDividers(Node node)
        {
            if (node == null || node.Pane != null) return;
            RemoveDividers(node.First);
            RemoveDividers(node.Second);
            node.Divider.Dispose();
        }

        private sealed class Node
        {
            public Panel Pane, Divider;
            public Node First, Second;
            public bool SideBySide;
            public double Fraction;
            public Rectangle Bounds;
        }
    }
}
