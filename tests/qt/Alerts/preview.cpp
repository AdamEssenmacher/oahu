#include "ControlsViewModelPreviews.h"
#include <QApplication>
#include <QQuickWindow>
#include <cstdio>

using OahuGenerated::ControlsViewModel;
using OahuGenerated::ControlsViewModelPreviews;

bool showAlerts(ControlsViewModel *model);

static void check(ControlsViewModel &model)
{
    const auto windows = QGuiApplication::topLevelWindows();
    auto *window = qobject_cast<QQuickWindow *>(windows.value(0));
    if (!window)
        qFatal("Missing preview window");
    auto property = [window](const char *name, const char *key) {
        auto *object = window->findChild<QObject *>(name);
        if (!object)
            qFatal("Missing control %s", name);
        return object->property(key);
    };
    if (property("summary", "text") != QStringLiteral("Weekly · 75% · 3x") ||
        !property("enabledSwitch", "checked").toBool() || property("frequency", "currentIndex") != 1 ||
        property("volume", "value") != 75 || property("repeats", "value") != 3)
        qFatal("QML did not receive the shared WeeklyAlerts fixture");

    if (const auto path = qEnvironmentVariable("OAHU_QT_CAPTURE"); !path.isEmpty()) {
        QCoreApplication::processEvents();
        if (!window->grabWindow().save(path))
            qFatal("Could not capture the preview window");
    }
    model.reset(); // No C# method runs. Captured state stays as it was.
    if (!model.enabled() || model.volume() != 75)
        qFatal("Preview reset changed captured state");
    model.editVolume(55);
    if (property("volume", "value") != 55 || ControlsViewModelPreviews::weeklyAlerts.model()->volume() != 75)
        qFatal("Preview edits must be local to one instance");
    std::puts("PASS native Qt preview of WeeklyAlerts and isolated edits");
}

int main(int argc, char **argv)
{
    QApplication app(argc, argv);
    if (app.arguments().contains("--list")) {
        for (const auto *entry : ControlsViewModelPreviews::entries())
            std::printf("%s\t%s\n", qPrintable(entry->id), qPrintable(entry->title));
        return 0;
    }
    const auto &preview = ControlsViewModelPreviews::weeklyAlerts;
    auto model = preview.model();
    if (!showAlerts(model.get()))
        return 1;
    if (app.arguments().contains("--check")) {
        check(*model);
        return 0;
    }
    return app.exec();
}
