using System.Text.Json;
using OpenATC.Server.Services;

namespace OpenATC.Tests;

public class ExternalDataTests
{
    [Fact]
    public void ReadsASimBriefPlan()
    {
        using var json = JsonDocument.Parse("""
        {
          "fetch": { "status": "Success" },
          "general": { "initial_altitude": "36000", "route": "SOXER Z90 LENOV" },
          "origin": { "icao_code": "EPWA", "plan_rwy": "29" },
          "destination": { "icao_code": "EDDF", "plan_rwy": "07R" },
          "aircraft": { "icaocode": "A20N" },
          "atc": { "callsign": "LOT381" },
          "alternate": {},
          "navlog": { "fix": [
            { "ident": "WA533", "pos_lat": "52.2", "pos_long": "20.8", "via_airway": "SOXE7G", "is_sid_star": "1", "stage": "CLB" },
            { "ident": "TOC", "pos_lat": "52.0", "pos_long": "18.0", "via_airway": "Z90", "is_sid_star": "0", "stage": "CRZ" },
            { "ident": "TOD", "pos_lat": "50.5", "pos_long": "11.0", "via_airway": "Z90", "is_sid_star": "0", "stage": "DSC" },
            { "ident": "DF454", "pos_lat": "50.1", "pos_long": "8.9", "via_airway": "FAWU1B", "is_sid_star": "1", "stage": "DSC" }
          ] }
        }
        """);
        var plan = FlightPlan.FromSimBrief(json.RootElement)!;
        Assert.Equal(("LOT381", "A20N", "EPWA", "29", "EDDF", "07R"),
            (plan.Callsign, plan.AircraftType, plan.Origin, plan.OriginRunway, plan.Destination, plan.DestinationRunway));
        Assert.Equal(("SOXE7G", "FAWU1B", 36_000), (plan.Sid, plan.Star, plan.CruiseAltitudeFt));
        Assert.Equal(new PlanFix("TOD", 50.5, 11.0), plan.TopOfDescent);
        Assert.Equal(2, plan.Fixes.Count);
    }

    [Fact]
    public void ToleratesEmptySimBriefFields()
    {
        using var json = JsonDocument.Parse("""
        { "origin": { "icao_code": "EPWA", "plan_rwy": {} }, "destination": { "icao_code": "KJFK" }, "general": { "route": {} },
          "navlog": { "fix": { "ident": "DCT", "pos_lat": "52", "pos_long": "20" } } }
        """);
        var plan = FlightPlan.FromSimBrief(json.RootElement)!;
        Assert.Null(plan.OriginRunway);
        Assert.Null(plan.Route);
        Assert.Single(plan.Fixes);
        Assert.Null(FlightPlan.FromSimBrief(JsonDocument.Parse("{}").RootElement));
    }

    [Fact]
    public void ReadsMetar()
    {
        Assert.Equal(new Metar("METAR EPWA 222000Z 09004KT Q1011", 1011),
            WeatherClient.Parse("""[{"icaoId":"EPWA","altim":1011,"rawOb":"METAR EPWA 222000Z 09004KT Q1011"}]"""));
        Assert.Null(WeatherClient.Parse(""));
        Assert.Null(WeatherClient.Parse("[]"));
    }

    [Fact]
    public async Task RecentMetarIsKnownWithoutTheNetwork()
    {
        var web = new StubWeb("""[{"icaoId":"EPWA","altim":1011,"rawOb":"METAR EPWA 222000Z 09004KT Q1011"}]""");
        var weather = new WeatherClient(new HttpClient(web), TimeProvider.System);
        Assert.Null(weather.Cached("EPWA"));
        Assert.Null(weather.Cached(null));
        Assert.Equal(0, web.Requests);

        var metar = await weather.GetMetarAsync("EPWA", default);
        Assert.Equal(metar, weather.Cached("EPWA"));
        await weather.GetMetarAsync("EPWA", default);
        Assert.Equal(1, web.Requests);
    }

    private sealed class StubWeb(string body) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body) });
        }
    }

    [Fact]
    public void BundledCentersAreUsable()
    {
        var centers = EnrouteCenters.Load();
        Assert.Equal("Warsaw Radar", centers.Nearest(52.2, 20.9)!.Name);
        Assert.Equal("New York Center", centers.Nearest(40.6, -73.8)!.Name);
        Assert.True(RadioFrequency.TryParseChannel(centers.Nearest(52.2, 20.9)!.Frequency, out _));
    }

    [Theory]
    [InlineData("Warsaw Delivery", ControllerRole.Delivery)]
    [InlineData("Kennedy Clearance", ControllerRole.Delivery)]
    [InlineData("Kennedy Ground", ControllerRole.Ground)]
    [InlineData("Frankfurt Apron", ControllerRole.Ground)]
    [InlineData("Warsaw Radar", ControllerRole.Center)]
    [InlineData("Paris Control", ControllerRole.Center)]
    [InlineData("Langen Director", ControllerRole.Approach)]
    [InlineData("Unicom", ControllerRole.Unknown)]
    public void ControllerRoles(string name, ControllerRole role) => Assert.Equal(role, ControllerStation.RoleOf(name));

    [Theory]
    [InlineData("A388", "SUPER")]
    [InlineData("A35K", "HEAVY")]
    [InlineData("A20N", null)]
    public void WakeCategories(string type, string? category) => Assert.Equal(category, WakeCategory.Of(type));
}
