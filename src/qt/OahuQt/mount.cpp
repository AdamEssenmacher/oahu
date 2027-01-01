#include "mount.h"
#include <QQmlEngine>
#include <QRandomGenerator>

namespace Oahu {

// Accessed on the Qt thread. Start below the preview ID range, above the
// range in which JavaScript numbers could accidentally round-trip every ID.
static QHash<int64_t, Model *> mounts;

int64_t registerMount(Model *model)
{
    static int64_t last = (QRandomGenerator::global()->generate64() & ((1ULL << 62) - 1)) | (1ULL << 53);
    if (last == INT64_MAX)
        return 0;
    QQmlEngine::setObjectOwnership(model, QQmlEngine::CppOwnership);
    mounts.insert(++last, model);
    return last;
}

void unregisterMount(int64_t id)
{
    // Do not run QML or destroy the sender in the middle of a native callback.
    mounts.remove(id);
}

Model *Mount::resolve(const QString &id)
{
    bool ok;
    const auto number = id.toLongLong(&ok);
    return ok && number > 0 && QString::number(number) == id ? mounts.value(number) : nullptr;
}

void Mount::setMountId(const QString &id)
{
    if (id == id_)
        return;
    id_ = id;
    disconnect(detach_);
    auto *next = resolve(id);
    const bool changed = model_ != next;
    model_ = next;
    if (next) {
        detach_ = connect(next, &Model::detaching, this, [this] {
            model_ = nullptr;
            Q_EMIT modelChanged();
        });
    }
    Q_EMIT mountIdChanged();
    if (changed)
        Q_EMIT modelChanged();
}

}
