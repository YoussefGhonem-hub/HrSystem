using FluentAssertions;
using HrSystem.Application.Features.Performance.Reviews;

namespace HrSystem.UnitTests.Performance;

/// <summary>P11: KPI_Evaluation_Score_Calculation.</summary>
public class ReviewScoreTests
{
    [Fact]
    public void Overall_Is_The_Weight_Weighted_Mean_Of_The_Ratings() =>
        ReviewScore.Overall(new[] { (5m, 60), (3m, 40) }).Should().Be(4.2m);

    [Fact]
    public void Weighted_Score_Is_Rating_Times_Weight_Percent()
    {
        ReviewScore.WeightedScore(5m, 60).Should().Be(3.0m);
        ReviewScore.WeightedScore(3m, 40).Should().Be(1.2m);
    }

    [Fact]
    public void No_Ratings_Is_Zero_And_Zero_Weights_Fall_Back_To_The_Plain_Mean()
    {
        ReviewScore.Overall(Array.Empty<(decimal, int)>()).Should().Be(0);
        ReviewScore.Overall(new[] { (4m, 0), (2m, 0) }).Should().Be(3m);
    }
}
