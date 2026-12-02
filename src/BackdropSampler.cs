using System;
using System.Collections.Generic;

namespace Pisces
{
    // Only the UI thread changes this set. Workers read immutable snapshots.
    internal static class BackdropSampler
    {
        internal static volatile HashSet<IntPtr> Exclusions=new HashSet<IntPtr>();

        internal static void RegisterPopup(IntPtr hwnd)
        {
            if(hwnd!=IntPtr.Zero && !Exclusions.Contains(hwnd))
                Exclusions=new HashSet<IntPtr>(Exclusions){hwnd};
        }
        internal static void UnregisterPopup(IntPtr hwnd)
        {
            if(!Exclusions.Contains(hwnd))return;
            var next=new HashSet<IntPtr>(Exclusions);
            next.Remove(hwnd);
            Exclusions=next;
        }
    }
}
