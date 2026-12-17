using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Windows;

namespace QDM.Core
{
    /// <summary>Drag finished files out of QDM into Explorer, the desktop, or any app that takes files.</summary>
    public static class FileDrag
    {
        /// <summary>True while QDM itself is the drag source, so its own drop zone ignores the drag.</summary>
        public static bool Active { get; private set; }

        public static bool Start(DependencyObject source, IEnumerable<string> paths)
        {
            var list = paths.Where(p => !string.IsNullOrEmpty(p) && (File.Exists(p) || Directory.Exists(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (list.Length == 0) return false;
            var data = new DataObject();
            var sc = new StringCollection(); sc.AddRange(list);
            data.SetFileDropList(sc);
            Active = true;
            try { DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Link); }
            catch (Exception ex) { Log.Warn("File drag failed: " + ex.Message); }
            finally { Active = false; }
            return true;
        }

        public static bool Moved(Point a, Point b) =>
            Math.Abs(a.X - b.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(a.Y - b.Y) >= SystemParameters.MinimumVerticalDragDistance;
    }
}
