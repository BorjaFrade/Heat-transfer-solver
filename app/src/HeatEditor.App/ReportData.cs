namespace HeatEditor.App;

/// How the run on screen was calculated.
sealed record RunStats(double Seconds, int Steps, int Unknowns);
