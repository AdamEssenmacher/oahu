#include "model.h"
#include "wire.h"
#include <QPointer>
#include <QCoreApplication>
#include <QTimer>

namespace Oahu {

bool Model::openWindow(const QString &uri, const QString &component, const QVariantMap &properties)
{
    QQmlEngine::setObjectOwnership(this, QQmlEngine::CppOwnership);
    engine_ = std::make_unique<QQmlApplicationEngine>();
    engine_->setInitialProperties(properties);
    engine_->loadFromModule(uri, component);
    auto *window = qobject_cast<QWindow *>(engine_->rootObjects().value(0));
    if (!window)
        return false;
    window->installEventFilter(this);
    return true;
}

bool Model::eventFilter(QObject *watched, QEvent *event)
{
    if (event->type() == QEvent::Close) {
        // Wait until Qt has accepted or vetoed the close. Merely hiding a window keeps it
        // subscribed. Use the application as receiver because close can destroy this model.
        QTimer::singleShot(0, qApp, [self = QPointer(this), window = QPointer(qobject_cast<QWindow *>(watched))] {
            if (self && self->engine_ && (!window || !window->isVisible()))
                self->port_.close(self->port_.context);
        });
    }
    return false;
}

void Model::closeWindow()
{
    // Destroy the QML bindings while the derived model is still alive.
    engine_.reset();
}

[[noreturn]] void Model::fault(const char *message) const
{
    port_.fault(port_.context, message);
    qFatal("The Oahu fault handler returned.");
}

int Model::readInt(const uint8_t *bytes, int size) const
{
    if (size > 0 && bytes)
        if (auto value = Wire::readInt({bytes, size_t(size)}))
            return *value;
    fault("Invalid Oahu integer state message.");
}

}
