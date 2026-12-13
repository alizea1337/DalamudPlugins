using Provenance.Modules.GrandCompany.Logic;

namespace Provenance.Modules.GrandCompany;

public sealed class CompanySettings
{
    public bool Supply { get; set; } = true;
    public bool Provisioning { get; set; } = true;
    public int ExcludedJobs { get; set; }
    public bool BonusOnly { get; set; }
    public bool Levelling { get; set; }

    public bool PreferNormal { get; set; }
    public bool FitsFirst { get; set; }

    internal CompanySelection Selection => new(Supply, Provisioning, ExcludedJobs, BonusOnly, Levelling, PreferNormal, FitsFirst);
}
