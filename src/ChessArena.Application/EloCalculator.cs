namespace ChessArena.Application;

public static class EloCalculator
{
    public static double ExpectedScore(int ratingA, int ratingB)
    {
        double E = 1.0 / (1.0 + Math.Pow(10.0, (ratingB - ratingA) / 400.0));
        return E;
    }

    public static (int newratingA, int newratingB) Calculate(
        int ratingA,
        int ratingB,
        double scoreA,
        int kFactor = 32
    )
    {
        double expectedA = ExpectedScore(ratingA, ratingB);
        int deltaA = (int)Math.Round(kFactor * (scoreA - expectedA));
        return (ratingA + deltaA, ratingB - deltaA);
    }
}
