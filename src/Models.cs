using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace HibernateTimer
{
    internal enum CapabilityKind { Available, Disabled, Unsupported, Unknown, PlanError }
    internal enum PlanKind { None, Active, Awaiting, AwaitingResult, Executing, Disabled, Completed, Failed, Missed, Expired, DuplicateRisk }
    internal enum RegistrationStatus { Verified, Uncertain, RolledBack, DuplicateRisk }

    internal sealed class HibernateCapability
    {
        public bool Available;
        public bool CanEnable;
        public CapabilityKind Kind;
        public string Message;
    }

    internal sealed class TaskSnapshot
    {
        public string Name;
        public string State;
        public string Description;
        public string Source;
        public int ActionCount;
        public int TriggerCount;
        public string ActionPath;
        public string ActionArguments;
        public int ActionType;
        public string PrincipalUserId;
        public string StartBoundary;
        public int TriggerType;
        public DateTime NextRunTime;
        public DateTime LastRunTime;
        public int LastTaskResult;
        public int NumberOfMissedRuns;
        public string Xml;
    }

    internal sealed class PlanState
    {
        public PlanKind Kind;
        public TaskSnapshot Snapshot;
        public DateTime? Target;
        public DateTime? LastRun;
        public int Result;
        public bool AnyExecuting;
    }

    internal sealed class RegistrationResult
    {
        public DateTime Target;
        public RegistrationStatus Status;
    }

    internal sealed class RemovalResult
    {
        public int Removed;
        public readonly List<string> Failed = new List<string>();
        public readonly List<string> Conflicts = new List<string>();
        public readonly List<string> Blocked = new List<string>();
    }

    internal static class PowerCapabilities
    {
        [DllImport("powrprof.dll")]
        private static extern uint CallNtPowerInformation(
            int informationLevel,
            IntPtr inputBuffer,
            uint inputBufferLength,
            IntPtr outputBuffer,
            uint outputBufferLength);

        public static HibernateCapability Read()
        {
            const int bufferLength = 256;
            IntPtr buffer = Marshal.AllocHGlobal(bufferLength);
            try
            {
                for (int i = 0; i < bufferLength; i++) Marshal.WriteByte(buffer, i, 0);
                uint status = CallNtPowerInformation(4, IntPtr.Zero, 0, buffer, bufferLength);
                if (status != 0) throw new InvalidOperationException("Windows power capability query failed: " + status);
                bool supportsS4 = Marshal.ReadByte(buffer, 6) != 0;
                bool hiberFilePresent = Marshal.ReadByte(buffer, 8) != 0;
                if (supportsS4 && hiberFilePresent)
                    return new HibernateCapability { Available = true, Kind = CapabilityKind.Available, Message = "休眠可用" };
                if (!supportsS4)
                    return new HibernateCapability
                    {
                        Available = false,
                        Kind = CapabilityKind.Unsupported,
                        Message = "Windows 报告休眠受硬件或系统策略限制。"
                    };
                if (!hiberFilePresent)
                    return new HibernateCapability
                    {
                        Available = false,
                        CanEnable = true,
                        Kind = CapabilityKind.Disabled,
                        Message = "启用后即可使用定时休眠。Windows 会请求管理员许可。"
                    };
                return new HibernateCapability
                {
                    Available = false,
                    Kind = CapabilityKind.Unsupported,
                    Message = "Windows 报告休眠受硬件或系统策略限制。"
                };
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
