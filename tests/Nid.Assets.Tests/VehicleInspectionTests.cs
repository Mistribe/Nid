using Nid.Assets.Domain;
using NodaTime;

namespace Nid.Assets.Tests;

/// <summary>#651: a private car's next technical inspection, suggested or the household's.</summary>
public class VehicleInspectionTests
{
    private static readonly LocalDate Registered = new(2020, 3, 10);

    [Fact]
    public void Registration_alone_suggests_four_years_after()
        => Assert.Equal(new NextInspection(new(2024, 3, 10), VehicleInspection.Registration), VehicleInspection.Next(null, Registered, null));

    [Fact]
    public void A_registration_whose_first_inspection_is_past_stays_on_it_overdue()
        => Assert.Equal(new(2024, 3, 10), VehicleInspection.Suggest(Registered, null)!.On);

    [Fact]
    public void A_recorded_inspection_suggests_two_years_after_it()
        => Assert.Equal(new NextInspection(new(2026, 2, 28), VehicleInspection.LastInspection), VehicleInspection.Next(null, Registered, new(2024, 2, 28)));

    [Fact]
    public void A_recorded_inspection_suggests_without_a_registration()
        => Assert.Equal(new(2027, 6, 1), VehicleInspection.Next(null, null, new(2025, 6, 1))!.On);

    [Fact]
    public void The_household_date_wins_while_it_is_after_the_last_inspection()
        => Assert.Equal(new NextInspection(new(2026, 1, 15), VehicleInspection.Household), VehicleInspection.Next(new(2026, 1, 15), Registered, new(2024, 2, 28)));

    [Fact]
    public void The_household_date_wins_without_any_inspection()
        => Assert.Equal(new NextInspection(new(2023, 9, 1), VehicleInspection.Household), VehicleInspection.Next(new(2023, 9, 1), Registered, null));

    [Theory]
    [InlineData(2024, 2, 28)] // the day of the inspection itself
    [InlineData(2023, 12, 1)]
    public void A_household_date_on_or_before_the_last_inspection_is_ignored(int year, int month, int day)
        => Assert.Equal(new NextInspection(new(2026, 2, 28), VehicleInspection.LastInspection),
            VehicleInspection.Next(new(year, month, day), Registered, new(2024, 2, 28)));

    [Fact]
    public void Nothing_known_suggests_nothing()
    {
        Assert.Null(VehicleInspection.Suggest(null, null));
        Assert.Null(VehicleInspection.Next(null, null, null));
    }

    [Fact]
    public void An_inspection_on_29_february_suggests_28_february()
        => Assert.Equal(new(2026, 2, 28), VehicleInspection.Suggest(null, new(2024, 2, 29))!.On);
}
