#pragma once

#include "oahu-qt.h"
#include "keyedlist.h"
#include <QColor>
#include <QObject>
#include <QPointer>
#include <QtQml/qqmlregistration.h>
#include <QQmlApplicationEngine>
#include <QWindow>
#include <functional>
#include <memory>

namespace Oahu {

// Connect the QML handlers before starting collection. Events sent while a
// handler drains the backlog join the queue behind the older occurrences.
class Events {
public:
    void push(const QVariant &value);
    void collect(std::function<void(const QVariant &)> send);

private:
    QList<QVariant> queue_;
    std::function<void(const QVariant &)> send_;
    bool draining_ = false;
    void drain();
};

class Model : public QObject {
    Q_OBJECT
    QML_ANONYMOUS
public:
    bool openWindow(const QString &uri, const QString &component, const QVariantMap &properties);
    void closeWindow();
    Q_SIGNAL void detaching();
    bool connectPort(const OahuPort &port);
    void deliver(int stream, const uint8_t *bytes, int size) noexcept;
    void complete(int64_t call) noexcept;

protected:
    explicit Model(const Wire::Schema &schema) : schema_(schema) {}
    bool eventFilter(QObject *watched, QEvent *event) override;
    virtual void subscribe() = 0;
    virtual void receive(int stream, QByteArrayView bytes) = 0;
    virtual void oahuCallCompleted(const QString &) {}
    void observe(int stream, bool replay = true);
    void run(int member, QStringView type = {}, const QVariant &argument = {});
    QString runAwaited(int member, QStringView type = {}, const QVariant &argument = {});
    void cancelCall(const QString &id);

private:
    const Wire::Schema &schema_;
    int pendingReplay_ = -1;
    QList<int> subscriptions_;
    int64_t lastCall_ = 0;
    QHash<int64_t, bool> pending_; // True once cancellation was requested.
    bool failed_ = false;
    OahuPort port_{};
    std::shared_ptr<QQmlApplicationEngine> engine_;
    QPointer<QObject> root_;
    void fault(const char *message);
};

int64_t registerMount(Model *model);
void unregisterMount(int64_t id);

// A mounted model skips window creation. Leave show out for a child-only
// provider. The table outlives all screens and factories never throw into .NET.
template<typename T, bool (*show)(T *) = nullptr>
const OahuProvider *provider()
{
    static const OahuProvider table{
        2, T::contractHash,
        []() -> void * {
            try { return new T; }
            catch (...) { return nullptr; }
        },
        [](void *model, const OahuPort *port, int32_t mounted) -> int32_t {
            try {
                auto *target = static_cast<T *>(model);
                return target->connectPort(*port) && (mounted || (show && show(target)));
            } catch (...) { return 0; }
        },
        [](void *model, int32_t stream, const uint8_t *bytes, int32_t size) noexcept {
            static_cast<T *>(model)->deliver(stream, bytes, size);
        },
        [](void *model, int64_t call) noexcept { static_cast<T *>(model)->complete(call); },
        [](void *model) noexcept {
            auto *target = static_cast<T *>(model);
            target->closeWindow();
            delete target;
        },
        [](void *model) -> int64_t {
            try { return registerMount(static_cast<T *>(model)); }
            catch (...) { return 0; }
        },
        unregisterMount
    };
    return &table;
}

}
