using System;
using System.Globalization;
using OptimalHunting.Domain;
using static HuntRiskEvaluatorTests;

internal static class CalibrationAnalyticsTests
{
    internal static void Run()
    {
        SummariesMeasurePredictionsAgainstObservedOutcomes();
        EmptyInputHasZeroTotals();
        CsvQuotesSpecialCharactersAndUsesInvariantNumbers();
    }

    private static void SummariesMeasurePredictionsAgainstObservedOutcomes()
    {
        CalibrationTrialRecord[] trials =
        [
            Trial("Bear", 0.5f, downed: 1, ticks: 200),
            Trial("Deer", 0.75f, escaped: true, ticks: 300),
            Trial("Bear", 1f, killed: 1, ticks: 100),
            Trial("Bear", 0.25f, ticks: 400)
        ];

        Check(CalibrationAnalyzer.SummarizeAll(trials) == new CalibrationSummary(
            "Overall", 4, 0.625f, 0.5f, 0.125f, 0.46875f, 0.25f, 250f),
            "Overall calibration includes every trial and treats a kill or downing as a failure");
        var scenarios = CalibrationAnalyzer.SummarizeByScenario(trials);
        Check(scenarios.Count == 2
            && scenarios[0] == new CalibrationSummary("Bear", 3, 1.75f / 3f, 1f / 3f, 0.25f, 1.8125f / 3f, 0f, 700f / 3f)
            && scenarios[1] == new CalibrationSummary("Deer", 1, 0.75f, 1f, -0.25f, 0.0625f, 1f, 300f),
            "Scenario summaries are ordered by name and keep signed error and escapes separate from observed safety");
    }

    private static void EmptyInputHasZeroTotals()
    {
        Check(CalibrationAnalyzer.SummarizeAll([]) == new CalibrationSummary("Overall", 0, 0, 0, 0, 0, 0, 0)
            && CalibrationAnalyzer.SummarizeByScenario([]).Count == 0,
            "An empty trial set reports zero totals and no scenario entries");
    }

    private static void CsvQuotesSpecialCharactersAndUsesInvariantNumbers()
    {
        const string header = "ScenarioName,AnimalKind,PackSize,HunterCount,PredictedZeroDownedProbability," +
            "PredictedRetaliationProbability,ColonistsDowned,ColonistsKilled,MaxHunterDamageRatio," +
            "PreyEscapedOffMap,TicksToResolve\r\n";
        var originalCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            string csv = CalibrationAnalyzer.FormatCsv(
            [
                Trial("Pack, \"north\"\r\nrun", 0.75f, escaped: true) with { AnimalKind = "Muffalo\nadult" },
                Trial("Solo", 0.5f, downed: 1)
            ]);
            Check(csv == header + "\"Pack, \"\"north\"\"\r\nrun\",\"Muffalo\nadult\",4,2,0.75,0.5,0,0,0.25,True,100\r\n"
                + "Solo,Muffalo,4,2,0.5,0.5,1,0,0.25,False,100\r\n"
                && CalibrationAnalyzer.FormatCsv([]) == header,
                "CSV emits CRLF records, escapes embedded separators and line breaks, and uses invariant decimals");
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    private static CalibrationTrialRecord Trial(string name, float prediction, int downed = 0, int killed = 0,
        bool escaped = false, int ticks = 100) =>
        new(name, "Muffalo", 4, 2, prediction, 0.5f, downed, killed, 0.25f, escaped, ticks);
}
