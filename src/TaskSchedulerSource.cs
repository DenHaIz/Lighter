using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Microsoft.Win32;

namespace Lighter
{
    /// <summary>
    /// Task Scheduler (COM "Schedule.Service"): tasks that start at logon or at boot, plus every third-party task
    /// with any trigger (updaters on a schedule etc.). In the \Microsoft folders only logon/boot tasks are listed
    /// (the rest is hundreds of maintenance tasks), unless a task there runs a program from outside Windows.
    /// Whether a task is part of Windows is decided by the signature of what it runs, not by its folder.
    /// </summary>
    static class TaskSchedulerSource
    {
        const int EnumHidden = 1;
        static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

        static object Connect()
        {
            object svc = Com.Create("Schedule.Service");
            Com.Call(svc, "Connect");
            return svc;
        }

        public static List<AutorunItem> Load()
        {
            var list = new List<AutorunItem>();
            object svc = Connect();
            try { Walk(Com.Call(svc, "GetFolder", "\\"), "\\", list); }
            finally { Com.Release(svc); }
            return list;
        }

        /// <summary>One folder and its subfolders. A failure in one place skips only that task or folder.</summary>
        static void Walk(object folder, string folderPath, List<AutorunItem> list)
        {
            object tasks = null, subs = null;
            try
            {
                try { folderPath = (string)Com.Get(folder, "Path"); }
                catch { }
                try { tasks = Com.Call(folder, "GetTasks", EnumHidden); }
                catch { }
                if (tasks != null)
                {
                    int count = 0;
                    try { count = Convert.ToInt32(Com.Get(tasks, "Count")); }
                    catch { }
                    for (int i = 1; i <= count; i++)
                    {
                        object task = null;
                        try
                        {
                            task = Com.Get(tasks, "Item", i);
                            AutorunItem it;
                            try { it = FromTask(task, folderPath); }
                            catch
                            {
                                // The task is listed but its definition cannot be read: still show it,
                                // so nothing is hidden silently.
                                it = Unreadable(task, folderPath);
                            }
                            if (it != null) list.Add(it);
                        }
                        catch { } // deleted while we were reading
                        finally { Com.Release(task); }
                    }
                }

                try { subs = Com.Call(folder, "GetFolders", 0); }
                catch { }
                if (subs != null)
                {
                    int count = 0;
                    try { count = Convert.ToInt32(Com.Get(subs, "Count")); }
                    catch { }
                    for (int i = 1; i <= count; i++)
                    {
                        object sub;
                        try { sub = Com.Get(subs, "Item", i); }
                        catch { continue; }
                        Walk(sub, folderPath, list);   // the subfolder reads its own path
                    }
                }
            }
            finally
            {
                Com.Release(tasks);
                Com.Release(subs);
                Com.Release(folder);
            }
        }

        static bool IsSystemFolder(string folderPath)
        {
            return folderPath.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase);
        }

        static bool InWindows(string path)
        {
            return !string.IsNullOrEmpty(path) && path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase);
        }

        class ExecAction
        {
            public string Command, Exe;
        }

        static TaskTriggers TriggerFlag(string localName)
        {
            switch (localName)
            {
                case "LogonTrigger": return TaskTriggers.Logon;
                case "BootTrigger": return TaskTriggers.Boot;
                case "TimeTrigger": case "CalendarTrigger": return TaskTriggers.Schedule;
                case "IdleTrigger": return TaskTriggers.Idle;
                case "EventTrigger": return TaskTriggers.Event;
                case "SessionStateChangeTrigger": return TaskTriggers.Session;
                case "RegistrationTrigger": return TaskTriggers.Registration;
                // Undocumented ones such as WnfStateChangeTrigger (a system state change) still start the task.
                default: return localName.EndsWith("Trigger", StringComparison.Ordinal) ? TaskTriggers.Event : TaskTriggers.Unknown;
            }
        }

        static XmlElement Child(XmlNode parent, string localName)
        {
            if (parent == null) return null;
            foreach (XmlNode n in parent.ChildNodes)
                if (n.NodeType == XmlNodeType.Element && n.LocalName == localName) return (XmlElement)n;
            return null;
        }

        static IEnumerable<XmlElement> Children(XmlNode parent)
        {
            if (parent == null) yield break;
            foreach (XmlNode n in parent.ChildNodes)
                if (n.NodeType == XmlNodeType.Element) yield return (XmlElement)n;
        }

        static string Text(XmlNode parent, string localName)
        {
            var e = Child(parent, localName);
            return e == null ? "" : e.InnerText.Trim();
        }

        /// <summary>One COM call per task (its XML); the triggers decide early whether to read the rest.</summary>
        static AutorunItem FromTask(object task, string folderPath)
        {
            string xml = (string)Com.Get(task, "Xml");
            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(xml);
            XmlElement root = doc.DocumentElement;

            // Triggers that are switched off (<Enabled>false</Enabled>) never start the task.
            var triggers = TaskTriggers.Unknown;
            foreach (var t in Children(Child(root, "Triggers")))
                if (!string.Equals(Text(t, "Enabled"), "false", StringComparison.OrdinalIgnoreCase))
                    triggers |= TriggerFlag(t.LocalName);

            bool system = IsSystemFolder(folderPath);
            if (triggers == TaskTriggers.Unknown) return null;   // nothing starts it by itself

            // Every <Exec> action (an action may carry an id: <Exec id="…">); the one that runs something from
            // outside Windows is what the task is judged by.
            var execs = new List<ExecAction>();
            string comClass = null;
            foreach (var a in Children(Child(root, "Actions")))
            {
                if (a.LocalName == "Exec")
                {
                    string path = Text(a, "Command"), args = Text(a, "Arguments"), dir = Text(a, "WorkingDirectory");
                    string cmd = PathUtil.Quote(path) + (args.Length > 0 ? " " + args : "");
                    string workDir = dir.Length > 0 ? Environment.ExpandEnvironmentVariables(dir.Trim('"')) : null;
                    execs.Add(new ExecAction { Command = cmd, Exe = PathUtil.ExtractExe(cmd, workDir) });
                }
                else if (a.LocalName == "ComHandler" && comClass == null) comClass = Text(a, "ClassId");
            }
            var main = execs.FirstOrDefault(e => !InWindows(e.Exe)) ?? execs.FirstOrDefault();

            // \Microsoft: only what starts at logon/boot, or what runs a program from outside Windows.
            if (system && (triggers & (TaskTriggers.Logon | TaskTriggers.Boot)) == 0 && (main == null || InWindows(main.Exe)))
                return null;

            string cmdText = "", exe = "", signPath = "";
            bool isSystem = false;
            if (main != null)
            {
                cmdText = main.Command + (execs.Count > 1 ? "  (+" + (execs.Count - 1) + ")" : "");
                exe = signPath = main.Exe;
            }
            else if (comClass != null)
            {
                cmdText = "COM " + comClass;
                // A COM handler runs a DLL: its signature tells whose task it is.
                signPath = ComServer(comClass);
                if (signPath.Length == 0) isSystem = system;   // nothing to check: trust the folder
            }

            var it = new AutorunItem
            {
                Kind = SourceKind.Task,
                Name = (string)Com.Get(task, "Name"),
                TaskPath = (string)Com.Get(task, "Path"),
                Command = cmdText,
                ExePath = exe,
                SignPath = signPath,
                Enabled = (bool)Com.Get(task, "Enabled"),
                TaskFolder = folderPath,
                Triggers = triggers,
                RunAs = RunAsName(root),
                IsSystem = isSystem,
                CanToggle = true,
                CanDelete = true,
            };
            it.FileExists = exe.Length == 0 || PathUtil.SafeExists(exe);
            it.Publisher = PathUtil.GetPublisher(signPath);
            if (it.Publisher.Length == 0)
            {
                string author = Text(Child(root, "RegistrationInfo"), "Author");
                if (author.Length > 0 && !author.StartsWith("$(")) it.Publisher = author;
            }
            return it;
        }

        /// <summary>The DLL registered for a COM class (InprocServer32), or "".</summary>
        static string ComServer(string clsid)
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hklm.OpenSubKey(@"SOFTWARE\Classes\CLSID\" + clsid.Trim() + @"\InprocServer32"))
                {
                    string dll = k == null ? null : k.GetValue("") as string;
                    if (string.IsNullOrEmpty(dll)) return "";
                    dll = Environment.ExpandEnvironmentVariables(dll.Trim('"'));
                    if (!Path.IsPathRooted(dll)) dll = Path.Combine(Environment.SystemDirectory, dll);
                    return PathUtil.SafeExists(dll) ? dll : "";
                }
            }
            catch { return ""; }
        }

        static AutorunItem Unreadable(object task, string folderPath)
        {
            try
            {
                var it = new AutorunItem
                {
                    Kind = SourceKind.Task,
                    Name = (string)Com.Get(task, "Name"),
                    TaskPath = (string)Com.Get(task, "Path"),
                    TaskFolder = folderPath,
                    // Under \Microsoft it is most likely a protected Windows task: listed, but only under "All".
                    IsSystem = IsSystemFolder(folderPath),
                    CanToggle = true,
                    CanDelete = true,
                };
                try { it.Enabled = (bool)Com.Get(task, "Enabled"); }
                catch { }
                return it;
            }
            catch { return null; }
        }

        /// <summary>
        /// The account from &lt;Principal&gt;: a user name (without domain), SYSTEM, or a group such as
        /// "Users" (the task then runs for everyone who logs on).
        /// </summary>
        static string RunAsName(XmlElement root)
        {
            var principal = Child(Child(root, "Principals"), "Principal");
            if (principal == null) return "";
            string id = Text(principal, "UserId");
            if (id.Length == 0) id = Text(principal, "GroupId");
            return Accounts.Name(id);
        }

        static object GetTask(object svc, string taskPath)
        {
            object root = Com.Call(svc, "GetFolder", "\\");
            try { return Com.Call(root, "GetTask", taskPath); }
            finally { Com.Release(root); }
        }

        public static void SetEnabled(string taskPath, bool enabled)
        {
            object svc = Connect();
            try
            {
                object task = GetTask(svc, taskPath);
                try { Com.Set(task, "Enabled", enabled); }
                finally { Com.Release(task); }
            }
            finally { Com.Release(svc); }
        }

        public static string Delete(AutorunItem it)
        {
            object svc = Connect();
            try
            {
                object task = GetTask(svc, it.TaskPath);
                string xml;
                try { xml = (string)Com.Get(task, "Xml"); }
                finally { Com.Release(task); }
                string backup = Backup.SaveText(it.Name, ".xml", xml);
                int slash = it.TaskPath.LastIndexOf('\\');
                string folderPath = slash <= 0 ? "\\" : it.TaskPath.Substring(0, slash);
                object folder = Com.Call(svc, "GetFolder", folderPath);
                try { Com.Call(folder, "DeleteTask", it.TaskPath.Substring(slash + 1), 0); }
                finally { Com.Release(folder); }
                return backup;
            }
            finally { Com.Release(svc); }
        }
    }
}
