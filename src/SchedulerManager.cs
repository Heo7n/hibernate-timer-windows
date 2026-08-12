using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace HibernateTimer
{
    internal sealed class SchedulerManager : IDisposable
    {
        private const int FileNotFoundHResult = unchecked((int)0x80070002);
        private readonly WindowsIdentity identity;
        private readonly string userSid;
        private readonly string taskName;
        private readonly string legacyTaskName = "Codex_Hibernate_Timer";
        private readonly string taskDescription;
        private object serviceObject;
        private object folderObject;

        public SchedulerManager(WindowsIdentity identity)
        {
            this.identity = identity;
            userSid = identity.User.Value;
            taskName = "Codex_Hibernate_Timer_" + userSid.Replace('-', '_');
            taskDescription = "CodexTools 定时休眠计划 | " + userSid;
        }

        private dynamic Folder
        {
            get
            {
                if (folderObject != null) return folderObject;
                Type type = Type.GetTypeFromProgID("Schedule.Service", true);
                serviceObject = Activator.CreateInstance(type);
                dynamic service = serviceObject;
                service.Connect();
                folderObject = service.GetFolder("\\");
                return folderObject;
            }
        }

        private dynamic Service
        {
            get { var unused = Folder; return serviceObject; }
        }

        private void ResetConnection()
        {
            ReleaseCom(folderObject);
            ReleaseCom(serviceObject);
            folderObject = null;
            serviceObject = null;
        }

        public TaskSnapshot GetTaskSnapshot(string name)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    dynamic registered = Folder.GetTask("\\" + name);
                    if (registered == null) return null;
                    return ConvertRegisteredTask(name, registered);
                }
                catch (Exception exception)
                {
                    if (IsTaskNotFound(exception)) return null;
                    if (attempt == 0) { ResetConnection(); continue; }
                    throw;
                }
            }
            return null;
        }

        private static bool IsTaskNotFound(Exception exception)
        {
            return exception != null && exception.HResult == FileNotFoundHResult;
        }

        private static TaskSnapshot ConvertRegisteredTask(string name, dynamic registered)
        {
            dynamic definition = registered.Definition;
            int actionCount = (int)definition.Actions.Count;
            int triggerCount = (int)definition.Triggers.Count;
            dynamic action = actionCount > 0 ? definition.Actions.Item(1) : null;
            dynamic trigger = triggerCount > 0 ? definition.Triggers.Item(1) : null;
            int state = (int)registered.State;
            return new TaskSnapshot
            {
                Name = name,
                State = state == 1 ? "Disabled" : state == 2 ? "Queued" : state == 3 ? "Ready" : state == 4 ? "Running" : "Unknown",
                Description = Convert.ToString(definition.RegistrationInfo.Description),
                Source = Convert.ToString(definition.RegistrationInfo.Source),
                ActionCount = actionCount,
                TriggerCount = triggerCount,
                ActionPath = action == null ? "" : Convert.ToString(action.Path),
                ActionArguments = action == null ? "" : Convert.ToString(action.Arguments),
                ActionType = action == null ? -1 : (int)action.Type,
                PrincipalUserId = Convert.ToString(definition.Principal.UserId),
                StartBoundary = trigger == null ? "" : Convert.ToString(trigger.StartBoundary),
                TriggerType = trigger == null ? -1 : (int)trigger.Type,
                NextRunTime = (DateTime)registered.NextRunTime,
                LastRunTime = (DateTime)registered.LastRunTime,
                LastTaskResult = (int)registered.LastTaskResult,
                NumberOfMissedRuns = (int)registered.NumberOfMissedRuns,
                Xml = Convert.ToString(registered.Xml)
            };
        }

        private string AccountToSid(string account)
        {
            if (String.IsNullOrWhiteSpace(account)) return null;
            account = account.Trim();
            // SecurityIdentifier also accepts short SDDL aliases such as "HO". A real Windows
            // account named "Ho" would therefore be misread as the Hyper-V Administrators group.
            // Only strings that actually look like SID values may take the direct parsing path.
            if (account.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
            {
                try { return new SecurityIdentifier(account).Value; }
                catch { return null; }
            }
            try { return ((SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier))).Value; }
            catch { return null; }
        }

        public bool IsOwned(TaskSnapshot snapshot, bool legacy)
        {
            if (snapshot == null) return false;
            try
            {
                if (snapshot.ActionCount != 1 || snapshot.TriggerCount != 1) return false;
                if (snapshot.ActionType != 0 || snapshot.TriggerType != 1) return false;
                DateTime.Parse(snapshot.StartBoundary);
                bool sameIdentityName = String.Equals((snapshot.PrincipalUserId ?? "").Trim(), identity.Name, StringComparison.OrdinalIgnoreCase);
                if (!sameIdentityName && !String.Equals(AccountToSid(snapshot.PrincipalUserId), userSid, StringComparison.OrdinalIgnoreCase)) return false;
                string expected = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe"));
                string actual = Path.GetFullPath(snapshot.ActionPath);
                if (!String.Equals(expected, actual, StringComparison.OrdinalIgnoreCase)) return false;
                if (!String.Equals((snapshot.ActionArguments ?? "").Trim(), "/h", StringComparison.OrdinalIgnoreCase)) return false;
                if (!legacy && snapshot.Description != taskDescription && snapshot.Description != "当前用户设置的定时休眠") return false;
                return true;
            }
            catch { return false; }
        }

        private TaskSnapshot GetOwnedSnapshot(string name, bool legacy)
        {
            TaskSnapshot snapshot = GetTaskSnapshot(name);
            if (snapshot == null) return null;
            if (!IsOwned(snapshot, legacy)) throw new InvalidOperationException("Task ownership conflict");
            return snapshot;
        }

        private TaskSnapshot GetOwnedLegacySnapshot()
        {
            TaskSnapshot snapshot = GetTaskSnapshot(legacyTaskName);
            return snapshot != null && IsOwned(snapshot, true) ? snapshot : null;
        }

        public PlanState GetPlanState()
        {
            TaskSnapshot current = GetOwnedSnapshot(taskName, false);
            TaskSnapshot legacy = GetOwnedLegacySnapshot();
            if (current != null && legacy != null)
            {
                DateTime? currentTarget = GetTarget(current);
                DateTime? legacyTarget = GetTarget(legacy);
                DateTime? nearest = currentTarget;
                if (!nearest.HasValue || (legacyTarget.HasValue && legacyTarget.Value < nearest.Value)) nearest = legacyTarget;
                return new PlanState
                {
                    Kind = PlanKind.DuplicateRisk,
                    Snapshot = current,
                    Target = nearest,
                    AnyExecuting = IsExecuting(current) || IsExecuting(legacy)
                };
            }
            TaskSnapshot snapshot = current ?? legacy;
            if (snapshot == null) return new PlanState { Kind = PlanKind.None };
            DateTime? start = null;
            DateTime parsed;
            if (DateTime.TryParse(snapshot.StartBoundary, out parsed)) start = parsed;
            DateTime? target = snapshot.NextRunTime.Year > 2000 ? snapshot.NextRunTime : start;
            if (snapshot.State == "Disabled") return new PlanState { Kind = PlanKind.Disabled, Snapshot = snapshot, Target = target };
            if (snapshot.NextRunTime.Year > 2000 && snapshot.NextRunTime > DateTime.Now)
                return new PlanState { Kind = PlanKind.Active, Snapshot = snapshot, Target = snapshot.NextRunTime };
            if (snapshot.State == "Running" || snapshot.State == "Queued")
                return new PlanState { Kind = PlanKind.Executing, Snapshot = snapshot, Target = target };
            bool belongsToCurrentPlan = start.HasValue && snapshot.LastRunTime.Year > 2000 &&
                snapshot.LastRunTime >= start.Value.AddSeconds(-5) && snapshot.LastRunTime <= DateTime.Now.AddSeconds(5);
            if (belongsToCurrentPlan)
                return new PlanState
                {
                    Kind = snapshot.LastTaskResult == 0 ? PlanKind.Completed : PlanKind.Failed,
                    Snapshot = snapshot,
                    LastRun = snapshot.LastRunTime,
                    Result = snapshot.LastTaskResult
                };
            if (snapshot.NumberOfMissedRuns > 0 || (start.HasValue && start.Value < DateTime.Now))
                return new PlanState { Kind = PlanKind.Missed, Snapshot = snapshot };
            return new PlanState { Kind = PlanKind.Expired, Snapshot = snapshot };
        }

        private static bool IsExecuting(TaskSnapshot snapshot)
        {
            return snapshot != null && (snapshot.State == "Running" || snapshot.State == "Queued");
        }

        private static DateTime? GetTarget(TaskSnapshot snapshot)
        {
            if (snapshot == null) return null;
            if (snapshot.NextRunTime.Year > 2000) return snapshot.NextRunTime;
            DateTime parsed;
            return DateTime.TryParse(snapshot.StartBoundary, out parsed) ? parsed : (DateTime?)null;
        }

        public RegistrationResult RegisterPlan(double minutes)
        {
            DateTime target = DateTime.Now.AddMinutes(minutes);
            TaskSnapshot existing = GetTaskSnapshot(taskName);
            if (existing != null && !IsOwned(existing, false)) throw new InvalidOperationException("Task ownership conflict");
            TaskSnapshot legacy = GetOwnedLegacySnapshot();
            dynamic folder = Folder;
            dynamic definition = Service.NewTask(0);
            definition.RegistrationInfo.Description = taskDescription;
            string registrationSource = "CodexTools.HibernateTimer/1.1/" + Guid.NewGuid().ToString("N");
            definition.RegistrationInfo.Source = registrationSource;
            definition.Principal.UserId = identity.Name;
            definition.Principal.LogonType = 3;
            definition.Principal.RunLevel = 0;
            definition.Settings.Enabled = true;
            definition.Settings.AllowDemandStart = true;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.WakeToRun = true;
            definition.Settings.StartWhenAvailable = false;
            definition.Settings.MultipleInstances = 2;
            definition.Settings.ExecutionTimeLimit = "PT72H";
            dynamic trigger = definition.Triggers.Create(1);
            trigger.StartBoundary = target.ToString("yyyy-MM-ddTHH:mm:ss");
            trigger.Enabled = true;
            dynamic action = definition.Actions.Create(0);
            action.Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "shutdown.exe");
            action.Arguments = "/h";
            Exception registrationError = null;
            try
            {
                folder.RegisterTaskDefinition(taskName, definition, 6, null, null, 3, null);
            }
            catch (Exception exception)
            {
                // The service can commit before the COM client reports a failure. Reconcile once;
                // never resubmit blindly because doing so can create an unintended second plan.
                registrationError = exception;
                ResetConnection();
            }

            ResetConnection();
            TaskSnapshot verify = null;
            Exception verificationError = null;
            try { verify = GetOwnedSnapshot(taskName, false); }
            catch (Exception exception) { verificationError = exception; }
            if (!ValidVerification(verify, target, registrationSource))
            {
                // A successful reconciliation that proves the requested plan is absent turns a
                // registration exception into a definite failure. A failed reconciliation remains uncertain.
                if (verificationError == null)
                {
                    if (registrationError != null) throw registrationError;
                    throw new InvalidOperationException("Task registration could not be verified");
                }
                return new RegistrationResult { Target = target, Status = RegistrationStatus.Uncertain };
            }

            bool legacyCleanupFailed = false;
            if (legacy != null && legacy.Name != taskName)
            {
                try { Folder.DeleteTask(legacy.Name, 0); }
                catch (Exception exception) { if (!IsTaskNotFound(exception)) ResetConnection(); }
                try { legacyCleanupFailed = GetTaskSnapshot(legacy.Name) != null; }
                catch { legacyCleanupFailed = true; }
            }
            if (legacyCleanupFailed)
            {
                bool restored;
                if (existing != null && !String.IsNullOrWhiteSpace(existing.Xml))
                {
                    try { Folder.RegisterTask(taskName, existing.Xml, 6, null, null, 3, null); }
                    catch { ResetConnection(); }
                    TaskSnapshot restoredSnapshot = GetTaskSnapshot(taskName);
                    restored = restoredSnapshot != null && IsOwned(restoredSnapshot, false) &&
                        String.Equals(restoredSnapshot.StartBoundary, existing.StartBoundary, StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    try { Folder.DeleteTask(taskName, 0); }
                    catch { ResetConnection(); }
                    restored = GetTaskSnapshot(taskName) == null;
                }
                if (!restored || existing != null)
                    return new RegistrationResult { Target = verify.NextRunTime, Status = RegistrationStatus.DuplicateRisk, LegacyCleanupFailed = true };
                return new RegistrationResult { Target = verify.NextRunTime, Status = RegistrationStatus.RolledBack, LegacyCleanupFailed = true };
            }
            return new RegistrationResult { Target = verify.NextRunTime, Status = RegistrationStatus.Verified };
        }

        private bool ValidVerification(TaskSnapshot snapshot, DateTime target, string registrationSource)
        {
            DateTime start;
            return snapshot != null && IsOwned(snapshot, false) &&
                String.Equals(snapshot.Source, registrationSource, StringComparison.Ordinal) &&
                DateTime.TryParse(snapshot.StartBoundary, out start) &&
                Math.Abs((start - target).TotalSeconds) <= 1 &&
                snapshot.NextRunTime.Year > 2000 && Math.Abs((snapshot.NextRunTime - target).TotalSeconds) <= 5;
        }

        public RemovalResult RemoveOwnedPlan()
        {
            var names = new List<string>();
            TaskSnapshot current = GetTaskSnapshot(taskName);
            if (current != null)
            {
                if (!IsOwned(current, false)) throw new InvalidOperationException("Task ownership conflict");
                names.Add(taskName);
            }
            TaskSnapshot legacy = GetTaskSnapshot(legacyTaskName);
            var result = new RemovalResult();
            if (legacy != null && !IsOwned(legacy, true)) result.Conflicts.Add(legacyTaskName);
            else if (legacy != null && !names.Contains(legacy.Name)) names.Add(legacy.Name);
            foreach (string name in names)
            {
                bool legacyName = String.Equals(name, legacyTaskName, StringComparison.OrdinalIgnoreCase);
                TaskSnapshot latest;
                try { latest = GetTaskSnapshot(name); }
                catch { result.Failed.Add(name); continue; }
                if (latest == null) { result.Removed++; continue; }
                if (!IsOwned(latest, legacyName)) { result.Conflicts.Add(name); continue; }
                try { Folder.DeleteTask(name, 0); }
                catch (Exception exception) { if (!IsTaskNotFound(exception)) ResetConnection(); }
                try
                {
                    if (GetTaskSnapshot(name) == null) result.Removed++;
                    else result.Failed.Add(name);
                }
                catch { result.Failed.Add(name); }
            }
            return result;
        }

        private static void ReleaseCom(object value)
        {
            if (value != null && Marshal.IsComObject(value))
            {
                try { Marshal.FinalReleaseComObject(value); } catch { }
            }
        }

        public void Dispose() { ResetConnection(); }
    }
}
