using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OptimalHunting.Domain;

public enum CalibrationTrialOutcome
{
    Completed,
    EscapedOffMap,
    Unstarted,
    TimedOut,
    Interrupted,
    DespawnedOther
}

public sealed record CalibrationTrialRecord(
    string ScenarioName, string AnimalKind, int PackSize, int HunterCount,
    float PredictedZeroDownedProbability, float PredictedRetaliationProbability,
    int ColonistsDowned, int ColonistsKilled, float MaxHunterDamageRatio,
    CalibrationTrialOutcome Outcome, int TicksToResolve, int? PrimaryKillTicks = null)
{
    public bool PreyEscapedOffMap => Outcome == CalibrationTrialOutcome.EscapedOffMap;
    public bool IsScoredOutcome => Outcome is CalibrationTrialOutcome.Completed or CalibrationTrialOutcome.EscapedOffMap;
    public bool ZeroDownedSucceeded => IsScoredOutcome && ColonistsDowned == 0 && ColonistsKilled == 0;
}

public sealed record CalibrationSummary(
    string ScenarioName, int TrialCount, float MeanPredictedSuccess, float ObservedZeroDownedRate,
    float CalibrationError, float MeanBrierScore, float EscapeOffMapRate, float MeanTicksToResolve,
    int ExcludedCount = 0);

public static class CalibrationAnalyzer
{
    public static CalibrationSummary SummarizeAll(IReadOnlyList<CalibrationTrialRecord> trials) =>
        Summarize("Overall", trials);

    public static IReadOnlyList<CalibrationSummary> SummarizeByScenario(IReadOnlyList<CalibrationTrialRecord> trials) =>
        trials.GroupBy(trial => trial.ScenarioName, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => Summarize(group.Key, group)).ToArray();

    public static string FormatCsv(IReadOnlyList<CalibrationTrialRecord> trials)
    {
        var csv = new StringBuilder(
            "ScenarioName,AnimalKind,PackSize,HunterCount,PredictedZeroDownedProbability," +
            "PredictedRetaliationProbability,ColonistsDowned,ColonistsKilled,MaxHunterDamageRatio," +
            "PreyEscapedOffMap,TicksToResolve,Outcome,PrimaryKillTicks\r\n");
        foreach (CalibrationTrialRecord trial in trials)
        {
            csv.Append(EscapeCsv(trial.ScenarioName)).Append(',').Append(EscapeCsv(trial.AnimalKind)).Append(',');
            csv.Append(CultureInfo.InvariantCulture,
                $"{trial.PackSize},{trial.HunterCount},{trial.PredictedZeroDownedProbability:R},{trial.PredictedRetaliationProbability:R},{trial.ColonistsDowned},{trial.ColonistsKilled},{trial.MaxHunterDamageRatio:R},{trial.PreyEscapedOffMap},{trial.TicksToResolve},{trial.Outcome},{trial.PrimaryKillTicks}\r\n");
        }
        return csv.ToString();
    }

    public static string FormatSummaryReport(IReadOnlyList<CalibrationTrialRecord> trials)
    {
        var report = new StringBuilder();
        report.AppendLine("Scenario | Scored | Excluded | Predicted | Observed | Error (predicted − observed) | Brier | Escaped | Mean ticks");
        foreach (CalibrationSummary summary in SummarizeByScenario(trials).Prepend(SummarizeAll(trials)))
        {
            report.AppendLine(FormattableString.Invariant(
                $"{summary.ScenarioName} | {summary.TrialCount} | {summary.ExcludedCount} | {summary.MeanPredictedSuccess:P1} | {summary.ObservedZeroDownedRate:P1} | {summary.CalibrationError:+0.0%;-0.0%;0.0%} | {summary.MeanBrierScore:F4} | {summary.EscapeOffMapRate:P1} | {summary.MeanTicksToResolve:F0}"));
        }
        return report.ToString();
    }

    private static CalibrationSummary Summarize(string scenarioName, IEnumerable<CalibrationTrialRecord> trials)
    {
        int count = 0;
        int excluded = 0;
        int successes = 0;
        int escapes = 0;
        long totalTicks = 0;
        double predictedSum = 0d;
        double brierSum = 0d;
        foreach (CalibrationTrialRecord trial in trials)
        {
            float prediction = trial.PredictedZeroDownedProbability;
            if (!trial.IsScoredOutcome || !float.IsFinite(prediction) || prediction is < 0f or > 1f)
            {
                excluded++;
                continue;
            }

            count++;
            int outcome = trial.ZeroDownedSucceeded ? 1 : 0;
            successes += outcome;
            escapes += trial.PreyEscapedOffMap ? 1 : 0;
            totalTicks += trial.TicksToResolve;
            predictedSum += prediction;
            double residual = (double)prediction - outcome;
            brierSum += residual * residual;
        }

        return count == 0
            ? new CalibrationSummary(scenarioName, 0, 0f, 0f, 0f, 0f, 0f, 0f, excluded)
            : new CalibrationSummary(scenarioName, count, (float)(predictedSum / count), (float)successes / count,
                (float)((predictedSum - successes) / count), (float)(brierSum / count), (float)escapes / count,
                (float)((double)totalTicks / count), excluded);
    }

    private static string EscapeCsv(string value) =>
        value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
