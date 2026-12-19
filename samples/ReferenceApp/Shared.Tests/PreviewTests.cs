using System.Text.Json;
using AdamE.Oahu.Testing;
using Xunit;

namespace ReferenceApp;

public sealed class PreviewTests
{
    [Fact]
    public void Weekly_alerts_are_available_to_both_native_catalogs()
    {
        using var capture = new MemoryStream();
        OahuPreviews.Capture(typeof(AlertPreviews).Assembly, capture);
        capture.Position = 0;
        using var document = JsonDocument.Parse(capture);
        var alerts = document.RootElement.GetProperty("previews").EnumerateArray()
            .Single(item => item.GetProperty("id").GetString() == "ControlsViewModel.WeeklyAlerts");
        Assert.Equal(typeof(IControlsViewModel).FullName, alerts.GetProperty("contract").GetProperty("name").GetString());

        using var loop = new OahuTestLoop();
        loop.Run(() => Assert.Equal("Weekly · 75% · 3x", AlertPreviews.WeeklyAlerts().Summary.Current));
    }
}
