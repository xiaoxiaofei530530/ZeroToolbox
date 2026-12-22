using System;

namespace AtasToolbox.Classic
{
    public enum RuntimePhase
    {
        Idle,
        Starting,
        WaitingLogin,
        Success,
        Failed
    }

    public enum LoginPhase
    {
        Idle,
        WaitingUser,
        Authenticating,
        Authenticated,
        Failed
    }

    public enum PathPhase
    {
        AutoSuccess,
        AutoFailed,
        ManualPending,
        ManualSpecified,
        ManualInvalid
    }

    public enum ActivityKind
    {
        Ready,
        Note,
        Start,
        Success,
        Error,
        Rollback
    }

    public sealed class ActivityItem
    {
        public ActivityItem() { }
        public ActivityItem(DateTime time, string tag, string text, ActivityKind kind)
        {
            Time = time; Tag = tag; Text = text; Kind = kind;
        }
        public DateTime Time { get; set; }
        public string Tag { get; set; }
        public string Text { get; set; }
        public ActivityKind Kind { get; set; }
    }

    public sealed class LauncherEvent
    {
        public string Code { get; set; }
        public string Tag { get; set; }
        public string Text { get; set; }
        public ActivityKind Kind { get; set; }
    }

    public sealed class DetectionResult
    {
        public bool Found { get; set; }
        public string Path { get; set; }
        public string Source { get; set; }
    }

    public sealed class OperationResult
    {
        public bool Success { get; set; }
        public int Code { get; set; }
        public string Detail { get; set; }
        public bool ReusedExistingInstance { get; set; }
        public int ProcessId { get; set; }
        public string BackupPath { get; set; }
    }
}
