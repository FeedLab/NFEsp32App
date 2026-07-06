using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SensorApp
{
    // Persists the user-chosen device name to internal flash (drive I:) so it
    // survives the reboot between provisioning and station mode. Reads/writes are
    // wrapped in try/catch: if the firmware has no internal storage, we fall back
    // to the default name and mDNS still works as "sensor.local".
    public static class DeviceSettings
    {
        private const string DefaultName = "sensor";
        private const string NamePath = @"I:\devicename.txt";

        public static string GetDeviceName()
        {
            // When persistence is disabled, never touch internal flash — just use the default.
            if (!Program.EnablePersistentName)
            {
                return DefaultName;
            }

            try
            {
                if (File.Exists(NamePath))
                {
                    string name = File.ReadAllText(NamePath);
                    if (!string.IsNullOrEmpty(name))
                    {
                        return name;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"GetDeviceName failed: {ex.Message}");
            }

            return DefaultName;
        }

        public static void SaveDeviceName(string name)
        {
            // When persistence is disabled, don't touch internal flash.
            if (!Program.EnablePersistentName)
            {
                return;
            }

            try
            {
                File.WriteAllText(NamePath, name);
                Debug.WriteLine($"Device name saved: '{name}'");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"SaveDeviceName failed (name won't persist): {ex.Message}");
            }
        }

        // Reduce free text to a valid DNS/mDNS label: lowercase a-z/0-9, other
        // characters become hyphens, leading/trailing hyphens trimmed, max 32 chars.
        public static string Sanitize(string input)
        {
            if (string.IsNullOrEmpty(input))
            {
                return DefaultName;
            }

            var sb = new StringBuilder();
            foreach (char c in input.ToLower())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('-');
                }

                if (sb.Length >= 32)
                {
                    break;
                }
            }

            string r = sb.ToString();
            int start = 0, end = r.Length;
            while (start < end && r[start] == '-') start++;
            while (end > start && r[end - 1] == '-') end--;
            r = r.Substring(start, end - start);

            return r.Length == 0 ? DefaultName : r;
        }
    }
}
