using AdamE.Oahu.Testing;

namespace ReferenceApp;

public static class AlertPreviews
{
    [OahuPreview]
    public static IControlsViewModel WeeklyAlerts()
    {
        var alerts = new Controls();
        alerts.Grant();
        alerts.Enabled.Edit(true);
        alerts.Frequency.Edit(Delivery.Weekly);
        alerts.Repeats.Edit(3);
        alerts.Volume.Edit(75);
        return alerts;
    }
}
