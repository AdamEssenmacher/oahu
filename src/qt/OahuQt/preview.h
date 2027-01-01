#pragma once

#include "model.h"

namespace Oahu {

// A catalog stores wire bytes in base64. Each call to model() opens an independent
// instance of the generated type against a native port, on the caller's Qt thread.
template<class T>
struct PreviewEntry {
    QString id;
    QString title;
    QHash<int, QByteArray> captures;
    QHash<int, int> edits; // Edit member number to stream number.

    std::unique_ptr<T> model() const
    {
        return std::make_unique<Instance>(*this);
    }

private:
    // The callback context lives exactly as long as the model, even if the
    // caller drops the catalog entry immediately after opening the preview.
    class Instance final : public T {
        QHash<int, QByteArray> replays_;
        QHash<int, int> edits_;
        QByteArray error_;

        static void subscribeStream(void *context, int32_t stream)
        {
            auto &self = *static_cast<Instance *>(context);
            const auto found = self.replays_.constFind(stream);
            if (found == self.replays_.cend())
                return; // Events have no replay. Model checks every other stream.
            const auto bytes = QByteArray::fromBase64Encoding(*found, QByteArray::AbortOnBase64DecodingErrors);
            if (!bytes || bytes.decoded.size() > INT32_MAX)
                throw Wire::Error("Invalid Qt preview capture.");
            self.deliver(stream, reinterpret_cast<const uint8_t *>(bytes.decoded.constData()), int(bytes.decoded.size()));
        }

        static void runMember(void *context, int32_t member, const uint8_t *bytes, int32_t size)
        {
            auto &self = *static_cast<Instance *>(context);
            const auto edit = self.edits_.constFind(member);
            if (edit != self.edits_.cend())
                self.deliver(*edit, bytes, size);
        }

    public:
        explicit Instance(const PreviewEntry &entry) : replays_(entry.captures), edits_(entry.edits)
        {
            OahuPort port{};
            port.context = this;
            port.subscribe = subscribeStream;
            port.unsubscribe = [](void *, int32_t) {};
            port.run = runMember;
            port.runAwaited = [](void *, int32_t, int64_t, const uint8_t *, int32_t) -> int32_t { return 1; };
            port.cancel = [](void *, int64_t) {};
            port.fault = [](void *context, const char *message) {
                static_cast<Instance *>(context)->error_ = message;
                qWarning("Oahu preview failed (%s)", message);
            };
            port.close = [](void *context) { static_cast<Instance *>(context)->closeWindow(); };
            if (!this->connectPort(port))
                throw Wire::Error(error_.constData());
            replays_.clear();
        }

        ~Instance() override { this->closeWindow(); }
    };
};

}
