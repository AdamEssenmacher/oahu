#include "model.h"
#include <QScopedValueRollback>
#include <QCoreApplication>
#include <QTimer>

namespace Oahu {

bool Model::openWindow(const QString &uri, const QString &component, const QVariantMap &properties)
{
    QQmlEngine::setObjectOwnership(this, QQmlEngine::CppOwnership);
    // Kirigami pages in simultaneous windows need the same QML type registry.
    // Share the engine on the GUI thread until the last window closes.
    static std::weak_ptr<QQmlApplicationEngine> shared;
    engine_ = shared.lock();
    if (!engine_) {
        engine_ = std::make_shared<QQmlApplicationEngine>();
        shared = engine_;
    }
    // A failed load must never claim an earlier screen's window.
    const auto index = engine_->rootObjects().size();
    engine_->setInitialProperties(properties);
    engine_->loadFromModule(uri, component);
    engine_->setInitialProperties({});
    root_ = engine_->rootObjects().value(index);
    auto *window = qobject_cast<QWindow *>(root_.data());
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
            if (self && self->engine_ && self->port_.close && (!window || !window->isVisible()))
                self->port_.close(self->port_.context);
        });
    }
    return false;
}

void Events::push(const QVariant &value)
{
    if (!send_ && queue_.size() == 64)
        queue_.removeFirst();
    queue_.append(value);
    drain();
}

void Events::collect(std::function<void(const QVariant &)> send)
{
    if (!send_)
        send_ = std::move(send);
    drain();
}

void Events::drain()
{
    if (draining_ || !send_)
        return;
    QScopedValueRollback guard(draining_, true);
    while (!queue_.empty())
        send_(queue_.takeFirst());
}

bool Model::connectPort(const OahuPort &port)
{
    port_ = port;
    subscribe();
    return !failed_;
}

void Model::closeWindow()
{
    // The exporter owns cancellation on close. Drop completion routes and
    // detach first so a QML destruction handler cannot call a closing screen.
    const auto port = std::exchange(port_, {});
    pending_.clear();
    for (int stream : std::as_const(subscriptions_))
        port.unsubscribe(port.context, stream);
    subscriptions_.clear();
    if (port.context)
        Q_EMIT detaching();
    delete root_.data();
    engine_.reset();
}

void Model::fault(const char *message)
{
    if (failed_ || !port_.fault)
        return;
    failed_ = true;
    port_.fault(port_.context, message);
}

void Model::observe(int stream, bool replay)
{
    if (failed_)
        return;
    subscriptions_.append(stream);
    pendingReplay_ = replay ? stream : -1;
    port_.subscribe(port_.context, stream);
    if (pendingReplay_ != -1)
        fault("A Qt stream did not replay its current value.");
}

void Model::deliver(int stream, const uint8_t *bytes, int size) noexcept
{
    if (failed_ || !port_.subscribe)
        return;
    if (size < 0 || (size && !bytes))
        return fault("Invalid Qt message buffer.");
    if (!subscriptions_.contains(stream))
        return fault("Unknown Qt stream.");
    if (pendingReplay_ == stream)
        pendingReplay_ = -1;
    try {
        receive(stream, {reinterpret_cast<const char *>(bytes), size});
    } catch (const std::exception &e) {
        fault(e.what());
    } catch (...) {
        fault("Qt message delivery failed.");
    }
}

void Model::run(int member, QStringView type, const QVariant &argument)
{
    if (failed_ || !port_.run)
        return;
    try {
        const auto bytes = type.empty() ? QByteArray() : Wire::encode(schema_, type, argument);
        port_.run(port_.context, member, reinterpret_cast<const uint8_t *>(bytes.constData()), int(bytes.size()));
    } catch (const std::exception &e) {
        fault(e.what());
    }
}

QString Model::runAwaited(int member, QStringView type, const QVariant &argument)
{
    if (failed_ || !port_.runAwaited)
        return {};
    try {
        const auto bytes = type.empty() ? QByteArray() : Wire::encode(schema_, type, argument);
        if (lastCall_ == INT64_MAX)
            throw Wire::Error("Exhausted Qt call IDs.");
        const auto call = ++lastCall_;
        const auto done = port_.runAwaited(port_.context, member, call,
            reinterpret_cast<const uint8_t *>(bytes.constData()), int(bytes.size()));
        if (!done && !failed_ && port_.runAwaited) {
            pending_.insert(call, false);
            return QString::number(call);
        }
    } catch (const std::exception &e) {
        fault(e.what());
    }
    return {};
}

void Model::cancelCall(const QString &id)
{
    bool ok;
    const auto call = id.toLongLong(&ok);
    if (!ok || failed_ || id != QString::number(call))
        return;
    auto it = pending_.find(call);
    if (it != pending_.end() && !*it) {
        *it = true;
        port_.cancel(port_.context, call);
    }
}

void Model::complete(int64_t call) noexcept
{
    if (failed_ || !port_.subscribe)
        return;
    if (!pending_.remove(call))
        return fault("Completion for an unknown Qt call.");
    try {
        oahuCallCompleted(QString::number(call));
    } catch (...) {
        fault("Qt completion handler failed.");
    }
}

}
