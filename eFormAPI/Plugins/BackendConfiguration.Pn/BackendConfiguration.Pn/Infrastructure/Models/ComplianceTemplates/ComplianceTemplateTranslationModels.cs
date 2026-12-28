#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;

/// <summary>"Oversæt N skabeloner": how many listed templates miss a translation in an active language.</summary>
public sealed class ComplianceTemplateTranslationStatusModel
{
    /// <summary>Templates of "Alle skabeloner" with a text that has no row in an active language.</summary>
    public int TemplateCount { get; set; }

    /// <summary>False on a host without a translation service: the button is not offered.</summary>
    public bool Available { get; set; }
}

/// <summary>The outcome of "Oversæt N skabeloner".</summary>
public sealed class ComplianceTemplateTranslationResultModel
{
    /// <summary>Templates that were filled in this call (at most one batch).</summary>
    public int Templates { get; set; }

    /// <summary>Texts that got a translation.</summary>
    public int Translated { get; set; }

    /// <summary>Texts the translator did not answer; they are tried again on the next run.</summary>
    public int Untranslated { get; set; }

    /// <summary>The translator failed repeatedly, so the run stopped before every template was done.</summary>
    public bool Stopped { get; set; }

    /// <summary>Templates that still miss a translation after the run (the new N of the button).</summary>
    public int Remaining { get; set; }
}
