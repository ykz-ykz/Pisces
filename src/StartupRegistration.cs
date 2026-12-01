using System;
using Microsoft.Win32;
using System.Windows.Forms;

namespace Pisces
{
    internal static class StartupRegistration
    {
        const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name="Pisces";
        static string Command { get { return "\"" + Application.ExecutablePath + "\" --background"; } }

        public static string Read()
        {
            using(var key=Registry.CurrentUser.OpenSubKey(Key))
                return key==null ? null : key.GetValue(Name) as string;
        }
        public static bool Enabled { get { return String.Equals(Read(),Command,StringComparison.OrdinalIgnoreCase); } }
        public static void Save(bool enabled,Action savePreferences)
        {
            string previous=Read();
            string next=enabled ? Command : null;
            if(!String.Equals(previous,next,StringComparison.OrdinalIgnoreCase))
            {
                using(var key=Registry.CurrentUser.CreateSubKey(Key))
                {
                    if(enabled)key.SetValue(Name,next);
                    else key.DeleteValue(Name,false);
                    try { savePreferences(); }
                    catch
                    {
                        if(previous==null) key.DeleteValue(Name,false);
                        else key.SetValue(Name,previous);
                        throw;
                    }
                }
            }
            else savePreferences();
        }
    }
}
