using System;
using System.Collections.Generic;
using System.ServiceProcess;
using Microsoft.Win32;

namespace Lighter
{
    /// <summary>Services with automatic start, plus the ones Lighter has disabled (so they can be turned back on).</summary>
    static class ServiceSource
    {
        // Original start type of services disabled by Lighter: value name = service, data = "auto" | "delayed".
        const string RecordKey = @"SOFTWARE\Lighter\DisabledServices";
        const string ServicesKey = @"SYSTEM\CurrentControlSet\Services\";

        const int SERVICE_USER_SERVICE = 0x40, SERVICE_USERSERVICE_INSTANCE = 0x80;

        public static List<AutorunItem> Load()
        {
            var list = new List<AutorunItem>();
            var ours = ReadRecords();
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                var instancesRunning = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                foreach (var sc in ServiceController.GetServices())
                {
                    using (sc)
                    {
                        // Per-user services (CDPUserSvc_1a2b3c...): one instance per logged-on user, created from a
                        // template at logon. The SCM refuses to reconfigure instances; they are listed once, as their
                        // template (below).
                        int type = ServiceType(hklm, sc.ServiceName);
                        if ((type & SERVICE_USERSERVICE_INSTANCE) != 0)
                        {
                            string template = TemplateOf(sc.ServiceName);
                            bool run = false;
                            try { run = sc.Status == ServiceControllerStatus.Running; }
                            catch { }
                            bool prev;
                            instancesRunning[template] = (instancesRunning.TryGetValue(template, out prev) && prev) || run;
                            continue;
                        }
                        ServiceStartMode mode;
                        try { mode = sc.StartType; }
                        catch { continue; }
                        bool disabledByUs = mode == ServiceStartMode.Disabled && ours.ContainsKey(sc.ServiceName);
                        if (mode != ServiceStartMode.Automatic && !disabledByUs) continue;

                        bool? running = null;
                        try { running = sc.Status == ServiceControllerStatus.Running; }
                        catch { }
                        var it = FromRegistry(hklm, sc.ServiceName, sc.DisplayName, mode == ServiceStartMode.Automatic, ours);
                        it.Running = running;
                        list.Add(it);
                    }
                }

                // Per-user service templates are not returned by the SCM enumeration: read them from the registry.
                using (var services = hklm.OpenSubKey(ServicesKey))
                    if (services != null)
                        foreach (string name in services.GetSubKeyNames())
                        {
                            try
                            {
                                int start;
                                string display;
                                using (var k = services.OpenSubKey(name))
                                {
                                    if (k == null) continue;
                                    int type = ToInt(k.GetValue("Type"), 0);
                                    if ((type & SERVICE_USER_SERVICE) == 0 || (type & SERVICE_USERSERVICE_INSTANCE) != 0) continue;
                                    start = ToInt(k.GetValue("Start"), 3);
                                    display = Convert.ToString(k.GetValue("DisplayName")) ?? name;
                                }
                                bool disabledByUs = start == 4 && ours.ContainsKey(name);
                                if (start != 2 && !disabledByUs) continue;
                                var it = FromRegistry(hklm, name, Native.LoadIndirect(display) ?? name, start == 2, ours);
                                it.PerUser = true;
                                it.Account = "";   // each instance runs as the user who is logged on
                                bool run;
                                if (instancesRunning.TryGetValue(name, out run)) it.Running = run;
                                list.Add(it);
                            }
                            catch { } // one locked key must not hide the rest
                        }
            }
            return list;
        }

        static AutorunItem FromRegistry(RegistryKey hklm, string name, string display, bool enabled, Dictionary<string, string> ours)
        {
            string image = "", dll = null, account = "";
            bool delayed = false;
            try
            {
                using (var k = hklm.OpenSubKey(ServicesKey + name))
                {
                    if (k != null)
                    {
                        image = Convert.ToString(k.GetValue("ImagePath")) ?? "";
                        delayed = ToInt(k.GetValue("DelayedAutostart"), 0) == 1;
                        account = Convert.ToString(k.GetValue("ObjectName")) ?? "";
                        using (var p = k.OpenSubKey("Parameters"))
                            if (p != null) dll = p.GetValue("ServiceDll") as string;
                    }
                }
            }
            catch (System.Security.SecurityException) { } // some service keys are locked down even for admins
            string orig;
            if (!enabled && ours.TryGetValue(name, out orig)) delayed = orig == "delayed";

            var it = new AutorunItem
            {
                Kind = SourceKind.Service,
                Name = display,
                ServiceName = name,
                Command = image,
                Enabled = enabled,
                Delayed = delayed,
                CanToggle = true,
                CanDelete = false,
            };
            it.ExePath = PathUtil.ExtractExe(image);
            it.FileExists = image.Length == 0 || PathUtil.SafeExists(it.ExePath);
            // svchost-hosted services: the DLL tells who actually made the service.
            if (dll != null) dll = Environment.ExpandEnvironmentVariables(dll);
            it.SignPath = PathUtil.SafeExists(dll) ? dll : it.ExePath;
            it.Publisher = PathUtil.GetPublisher(it.SignPath);
            it.Account = Accounts.Name(account);
            return it;
        }

        static int ServiceType(RegistryKey hklm, string name)
        {
            try
            {
                using (var k = hklm.OpenSubKey(ServicesKey + name))
                    return k == null ? 0 : ToInt(k.GetValue("Type"), 0);
            }
            catch { return 0; }
        }

        /// <summary>"CDPUserSvc_1a2b3c" → "CDPUserSvc".</summary>
        static string TemplateOf(string instance)
        {
            int i = instance.LastIndexOf('_');
            return i > 0 ? instance.Substring(0, i) : instance;
        }

        static int ToInt(object v, int fallback)
        {
            if (v is int) return (int)v;
            int n;
            return v != null && int.TryParse(Convert.ToString(v), out n) ? n : fallback;
        }

        static Dictionary<string, string> ReadRecords()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var k = Registry.LocalMachine.OpenSubKey(RecordKey))
                if (k != null)
                    foreach (string name in k.GetValueNames())
                        result[name] = Convert.ToString(k.GetValue(name));
            return result;
        }

        public static void SetEnabled(AutorunItem it, bool enabled)
        {
            string orig;
            bool delayed = enabled && ReadRecords().TryGetValue(it.ServiceName, out orig) ? orig == "delayed" : it.Delayed;
            if (it.PerUser) SetTemplateStart(it.ServiceName, enabled ? 2 : 4, enabled ? (bool?)delayed : null);
            else Native.SetServiceStart(it.ServiceName, enabled ? Native.SERVICE_AUTO_START : Native.SERVICE_DISABLED,
                enabled ? (bool?)delayed : null);

            // The note of the original start type is written only once the change has worked.
            if (!enabled)
            {
                using (var k = Registry.LocalMachine.CreateSubKey(RecordKey))
                    k.SetValue(it.ServiceName, it.Delayed ? "delayed" : "auto");
            }
            else
            {
                using (var k = Registry.LocalMachine.OpenSubKey(RecordKey, true))
                    if (k != null) k.DeleteValue(it.ServiceName, false);
                it.Delayed = delayed;
            }
            it.Enabled = enabled;
        }

        /// <summary>
        /// A per-user service template is configured through its registry values (the supported way: the SCM
        /// does not change templates or instances). Takes effect for each user at the next logon.
        /// </summary>
        static void SetTemplateStart(string name, int start, bool? delayed)
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var k = hklm.OpenSubKey(ServicesKey + name, true))
            {
                if (k == null) throw new InvalidOperationException(L.T("Служба не найдена.", "Service not found."));
                k.SetValue("Start", start, RegistryValueKind.DWord);
                if (delayed.HasValue) k.SetValue("DelayedAutostart", delayed.Value ? 1 : 0, RegistryValueKind.DWord);
            }
        }
    }
}
