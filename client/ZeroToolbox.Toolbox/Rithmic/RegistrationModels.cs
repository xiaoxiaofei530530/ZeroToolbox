using System;
using System.Threading;
using System.Threading.Tasks;

namespace AtasToolbox.Rithmic
{
    /// <summary>Visible lifecycle of a registration run. Completed is the only state that grants credentials.</summary>
    public enum RithmicStage
    {
        Idle, Initializing, Ready, LoadingOcr, CreatingMail, OpeningSignup, FillingForm,
        SolvingCaptcha, SigningAgreements, WaitingActivationEmail, ReplacingMail, Activating,
        Completed, Failed, Cancelled
    }

    public sealed class RithmicRunOptions
    {
        public int TrialDays { get; set; } = 30;
        public string MailProvider { get; set; } = "mail.tm";
        public string TrialLabel { get { return TrialDays == 14 ? "14 天" : "30 天"; } }
        public string Customer { get { return TrialDays == 14 ? "Bulenox" : "AMPGlobal"; } }
        public RithmicRunOptions Clone()
        {
            return new RithmicRunOptions { TrialDays = TrialDays, MailProvider = MailProvider };
        }
    }

    public sealed class RithmicAccount
    {
        public string Email { get; set; } = "";
        public string Password { get; set; } = "";
        public string Trial { get; set; } = "";
        public string Agreements { get; set; } = "";
        public string MailProvider { get; set; } = "";
        public string ActivatedAt { get; set; } = "";
    }

    public interface IRithmicRegistrationObserver
    {
        void ReportStage(RithmicStage stage, string detail = "");
        void Log(string message);
        void AccountActivated(RithmicAccount account);
    }

    public interface IRithmicRegistrationEngine : IDisposable
    {
        bool IsReady { get; }
        string Mode { get; }
        Task InitializeAsync(Action<string> log, CancellationToken cancellationToken = default);
        Task RunAsync(RithmicRunOptions options, IRithmicRegistrationObserver observer, CancellationToken cancellationToken);
        Task ResetAsync(Action<string> log, CancellationToken cancellationToken = default);
    }
}
