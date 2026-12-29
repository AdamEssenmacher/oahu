#pragma once

#include "oahu-qt.h"
#include <QObject>
#include <QQmlApplicationEngine>
#include <QWindow>
#include <memory>

namespace Oahu {

class Model : public QObject {
public:
    bool openWindow(const QString &uri, const QString &component, const QVariantMap &properties);
    void closeWindow();
    void connectPort(const OahuPort &port)
    {
        port_ = port;
        subscribe();
    }
    void deliver(int stream, const uint8_t *bytes, int size)
    {
        if (pendingReplay_ == stream)
            pendingReplay_ = -1;
        receive(stream, bytes, size);
    }
    virtual void complete(int64_t) { fault("Completion for an unknown Qt call."); }

protected:
    bool eventFilter(QObject *watched, QEvent *event) override;
    virtual void subscribe() = 0;
    virtual void receive(int stream, const uint8_t *bytes, int size) = 0;
    void observe(int stream)
    {
        pendingReplay_ = stream;
        port_.subscribe(port_.context, stream);
        if (pendingReplay_ != -1)
            fault("A Qt state did not replay its current value.");
    }
    void run(int member) { port_.run(port_.context, member, nullptr, 0); }
    int readInt(const uint8_t *bytes, int size) const;
    [[noreturn]] void fault(const char *message) const;

private:
    int pendingReplay_ = -1;
    OahuPort port_{};
    std::unique_ptr<QQmlApplicationEngine> engine_;
};

// The app supplies the window, the generated model supplies its contract hash.
// A static table outlives all windows. Nothing thrown in a factory crosses into .NET.
template<typename T, bool (*show)(T *)>
const OahuProvider *provider()
{
    static const OahuProvider table{
        1, T::contractHash,
        []() -> void * {
            try { return new T; }
            catch (...) { return nullptr; }
        },
        [](void *model, const OahuPort *port) -> int32_t {
            try {
                auto *target = static_cast<T *>(model);
                target->connectPort(*port);
                return show(target);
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
        }
    };
    return &table;
}

}
