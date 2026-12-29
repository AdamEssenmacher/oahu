#include "native.h"
#include "checks.h"
#include <QQmlApplicationEngine>

int main(int argc, char **argv)
{
    QApplication app(argc, argv);
    useDesktopStyle();
    CounterViewModel model;
    QQmlApplicationEngine engine;
    engine.setInitialProperties({{"model", QVariant::fromValue(&model)}});
    engine.loadFromModule("OahuCounter", "Main");
    if (engine.rootObjects().isEmpty())
        return 1;
    if (app.arguments().contains("--check"))
        checkCounters(1);
    return app.exec();
}
