using System;
using System.Collections.Generic;

namespace Lighter
{
    enum SourceKind { Registry, StartupFolder, Task, Service, Packaged }

    /// <summary>Registry places beyond Run/RunOnce (see <see cref="ExtraLocations"/>).</summary>
    enum Special { None, Winlogon, Ifeo, ActiveSetup, BootExecute, AppInit, UserLoad, LogonScript }

    /// <summary>Task Scheduler trigger types of a task; Unknown = the task definition could not be read.</summary>
    [Flags]
    enum TaskTriggers
    {
        Unknown = 0, Logon = 1, Boot = 2, Schedule = 4, Idle = 8, Event = 16, Session = 32, Registration = 64,
    }

    class AutorunItem : IRowInfo, IIconRow, ISwitchRow
    {
        public SourceKind Kind;
        public string Name = "";
        public string Command = "";
        public string ExePath = "";
        public string Publisher = "";
        public bool Enabled = true;
        public bool CanToggle;
        public bool CanDelete;
        public bool FileExists = true;
        /// <summary>Part of Windows: signed by Microsoft, or a task in the \Microsoft folder.</summary>
        public bool IsSystem;
        /// <summary>The file whose signature counts (the service DLL for svchost services).</summary>
        public string SignPath = "";
        public SigInfo Sig = SigInfo.NoFile;
        public Special Special;
        /// <summary>The entry can only be put back to the Windows default value, not removed (Winlogon in HKLM).</summary>
        public bool ResetToDefault;
        /// <summary>Not a Windows default: never hidden as "system", even when the file is signed by Microsoft.</summary>
        public bool AlwaysShow;
        public string DefaultValue;

        /// <summary>When it was turned off, as Windows recorded it.</summary>
        public DateTime? DisabledSince;
        /// <summary>When Lighter met it first; null: it was there before.</summary>
        public DateTime? FirstSeen;
        /// <summary>What it cost at the last sign-in; null: Windows did not measure it.</summary>
        public Impact Impact;

        public bool IsNew { get { return FirstSeen.HasValue && (DateTime.Now - FirstSeen.Value).TotalDays < Seen.Days; } }

        // Registry / startup folder
        public UserProfile User;     // whose HKCU / Startup folder; null = all users (HKLM, common folder)
        public string RegPath;
        public string ApprovedSub;   // StartupApproved subkey, null when Windows cannot disable the entry
        public string ApprovedName;
        public string FilePath;      // file in a startup folder
        public string RegLabel;      // e.g. HKCU\Run
        public bool Wow32;           // WOW6432Node key
        public bool Once;            // RunOnce: runs one time, cannot be disabled
        public bool CommonFolder;    // all-users startup folder

        /// <summary>A Store app's picture, when its program has no icon of its own.</summary>
        public string LogoPath;

        // Scheduler / services
        /// <summary>Whose %LOCALAPPDATA% and the like a task's command means; null: the system's.</summary>
        public UserProfile RunsFor;
        /// <summary>The task keeps its user's password: Windows gives it to nobody, so a copy goes without it.</summary>
        public bool KeepsPassword;
        public string TaskPath;
        public string TaskFolder;
        public TaskTriggers Triggers;
        public string RunAs = "";    // account the task runs as
        public string ServiceName;
        public bool Delayed;
        public bool? Running;
        public string Account = "";  // account a service runs as
        public bool PerUser;         // per-user service template (one instance per logged-on user)

        // Packaged app (MSIX) startup task
        public string PackageFamily;
        public string PackageFullName;
        public string PackagePublisher; // publisher of the package (from its manifest), when the exe itself is not signed
        public string TaskId;
        public int PackageState;

        // State and location are built on demand so they follow the current UI language.
        public string StateText
        {
            get
            {
                if (Kind == SourceKind.Service)
                    return !Enabled ? L.T("Отключена", "Disabled")
                        : Delayed ? L.T("С задержкой", "Delayed") : L.T("Сразу", "At once");
                if (Once) return L.T("Один раз", "Once");
                if (Special == Special.Winlogon || Special == Special.BootExecute || Special == Special.Ifeo || Special == Special.UserLoad || Special == Special.LogonScript || !CanToggle && Kind == SourceKind.Registry)
                    return L.T("Всегда", "Always");
                if (Kind == SourceKind.Packaged && !CanToggle)
                    return Enabled ? L.T("Включено политикой", "Enabled by policy") : L.T("Отключено политикой", "Disabled by policy");
                return Enabled ? L.T("Включено", "Enabled") : L.T("Отключено", "Disabled");
            }
        }

        public string Location
        {
            get
            {
                switch (Kind)
                {
                    case SourceKind.Registry:
                        return L.T("Реестр: ", "Registry: ") + RegLabel + (Wow32 ? L.T(" (32-бит)", " (32-bit)") : "");
                    case SourceKind.StartupFolder:
                        return CommonFolder ? L.T("Папка автозагрузки (общая)", "Startup folder (common)")
                            : L.T("Папка автозагрузки", "Startup folder");
                    case SourceKind.Task:
                        return L.T("Планировщик: ", "Scheduler: ") + TaskFolder + " · " + TriggerText(Triggers);
                    case SourceKind.Packaged:
                        return L.T("Приложение (MSIX): ", "App package (MSIX): ") + PackageFamily;
                    default:
                        string state = !Running.HasValue ? ""
                            : " · " + (Running.Value ? L.T("работает", "running") : L.T("остановлена", "stopped"));
                        return L.T("Служба: ", "Service: ") + ServiceName
                            + (PerUser ? L.T(" · для каждого пользователя", " · per user") : "") + state;
                }
            }
        }

        /// <summary>What starts a scheduled task.</summary>
        public string TriggersText { get { return TriggerText(Triggers); } }

        /// <summary>Whether a service works right now ("" when that is not known).</summary>
        public string RunningText
        {
            get { return !Running.HasValue ? "" : Running.Value ? L.T("Работает", "Running") : L.T("Остановлена", "Stopped"); }
        }

        static string TriggerText(TaskTriggers t)
        {
            if (t == TaskTriggers.Unknown) return L.T("нет доступа к заданию", "no access to the task");
            var parts = new List<string>();
            if ((t & TaskTriggers.Logon) != 0) parts.Add(L.T("при входе", "at logon"));
            if ((t & TaskTriggers.Boot) != 0) parts.Add(L.T("при загрузке", "at boot"));
            if ((t & TaskTriggers.Schedule) != 0) parts.Add(L.T("по расписанию", "on schedule"));
            if ((t & TaskTriggers.Idle) != 0) parts.Add(L.T("при простое", "on idle"));
            if ((t & TaskTriggers.Event) != 0) parts.Add(L.T("по событию", "on event"));
            if ((t & TaskTriggers.Session) != 0) parts.Add(L.T("при подключении/блокировке", "on connect/lock"));
            if ((t & TaskTriggers.Registration) != 0) parts.Add(L.T("при создании", "on creation"));
            return string.Join(", ", parts);
        }

        /// <summary>Whose entry it is: a user profile, everyone, or the account a task/service runs as.</summary>
        public string UserName
        {
            get
            {
                if (Kind == SourceKind.Task) return RunAs;
                if (Kind == SourceKind.Service) return Account;
                return User != null ? User.Name : L.T("Для всех", "Everyone");
            }
        }

        /// <summary>Marks machine-wide entries in <see cref="UserKey"/>; never a real account name.</summary>
        public const string EveryoneKey = "\u0001everyone";

        /// <summary>
        /// <see cref="UserName"/> for the user filter, the same in every UI language ("Для всех" and "Everyone"
        /// are both <see cref="EveryoneKey"/>).
        /// </summary>
        public string UserKey
        {
            get { return Kind != SourceKind.Task && Kind != SourceKind.Service && User == null ? EveryoneKey : UserName; }
        }

        /// <summary>Identifies the same entry across a refresh (which builds new objects), e.g. to keep the selection.</summary>
        public string Key
        {
            get
            {
                return string.Join("|", (int)Kind, (int)Special, User != null ? User.Sid : "", Wow32 ? "32" : "",
                    RegPath, ApprovedName, FilePath, TaskPath, ServiceName, PackageFamily, TaskId, Name, Special == Special.BootExecute ? Command : "");
            }
        }

        /// <summary>The entry for <see cref="Seen"/>: nothing in it depends on the language or on a new version of the program.</summary>
        public string SeenKey
        {
            get
            {
                return string.Join("|", Kind, Special, User != null ? User.Sid : "", Wow32 ? "32" : "", RegPath, ApprovedName, FilePath, TaskPath, ServiceName,
                    PackageFamily, TaskId, Special == Special.BootExecute ? Command : "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            }
        }

        /// <summary>
        /// The Publisher column: the verified signer, or why there is none ("Not signed · company from the file",
        /// which anyone can write into a file, so it is shown only as a hint).
        /// </summary>
        public string PublisherText
        {
            get
            {
                string company = Publisher.Length > 0 ? " · " + Publisher : "";
                switch (Sig.State)
                {
                    case SigState.Signed: return Sig.Signer;
                    case SigState.Invalid: return L.T("Подпись недействительна", "Invalid signature") + company;
                    case SigState.Unsigned: return L.T("Нет подписи", "Not signed") + company;
                    default: return FileExists ? Publisher : L.T("Файл не найден", "File not found");
                }
            }
        }

        /// <summary>Signed by nobody (or not validly): worth a look.</summary>
        public bool Unsigned
        {
            get { return Sig.State == SigState.Unsigned || Sig.State == SigState.Invalid; }
        }

        public RowKind RowKind
        {
            get { return !FileExists ? RowKind.Danger : (!Enabled ? RowKind.Dim : RowKind.Normal); }
        }

        public string IconPath
        {
            get { return FileExists ? LogoPath ?? ExePath : null; }
        }

        /// <summary>Before the publisher: red — the file is missing, amber — no valid signature.</summary>
        public int Dot { get { return !FileExists ? 3 : Unsigned ? 5 : 0; } }

        /// <summary>Drawn when the program has no icon of its own.</summary>
        public string Sign
        {
            get { return Kind == SourceKind.Task ? "@clock" : Kind == SourceKind.Service ? "@settings" : Kind == SourceKind.Packaged ? "@apps" : "@window"; }
        }

        public bool SwitchOn { get { return Enabled; } }
        public bool SwitchShown { get { return CanToggle; } }

        /// <summary>The file to show in Explorer: the shortcut itself for startup-folder entries.</summary>
        public string OpenPath
        {
            get { return Kind == SourceKind.StartupFolder ? FilePath : ExePath; }
        }
    }

    /// <summary>Dispatches enable/disable/delete to the source that owns the item.</summary>
    static class Autoruns
    {
        public static void SetEnabled(AutorunItem it, bool enabled)
        {
            switch (it.Kind)
            {
                case SourceKind.Registry:
                case SourceKind.StartupFolder:
                    if (it.Special != Special.None)
                    {
                        ExtraLocations.SetEnabled(it, enabled);
                        break;
                    }
                    if (it.ApprovedSub == null)
                        throw new InvalidOperationException(L.T("Эту запись нельзя отключить, только удалить.", "This entry cannot be disabled, only deleted."));
                    using (var root = HiveRoot.Open(it.User, true))
                        StartupApproved.Set(root.Key, it.ApprovedSub, it.ApprovedName, enabled);
                    it.Enabled = enabled;
                    it.DisabledSince = enabled ? (DateTime?)null : DateTime.Now;
                    break;
                case SourceKind.Task:
                    TaskSchedulerSource.SetEnabled(it.TaskPath, enabled);
                    it.Enabled = enabled;
                    break;
                case SourceKind.Service:
                    ServiceSource.SetEnabled(it, enabled);
                    break;
                case SourceKind.Packaged:
                    PackagedAppSource.SetEnabled(it, enabled);
                    break;
            }
        }

        /// <summary>Deletes the entry after saving a backup; returns the backup path.</summary>
        public static string Delete(AutorunItem it)
        {
            switch (it.Kind)
            {
                case SourceKind.Registry: return it.Special != Special.None ? ExtraLocations.Delete(it) : RegistryRunSource.Delete(it);
                case SourceKind.StartupFolder: return StartupFolderSource.Delete(it);
                case SourceKind.Task: return TaskSchedulerSource.Delete(it);
                case SourceKind.Packaged:
                    throw new InvalidOperationException(L.T("Автозапуск приложения из пакета нельзя удалить — только отключить или удалить само приложение.",
                        "A packaged app's startup task cannot be deleted, only disabled (or the app uninstalled)."));
                default: throw new InvalidOperationException(L.T("Службы не удаляются — их можно только отключить.", "Services are not deleted, only disabled."));
            }
        }
    }
}
