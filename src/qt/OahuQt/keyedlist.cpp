#include "keyedlist.h"
#include <QScopedValueRollback>
#include <QSet>

namespace Oahu {

int KeyedList::rowCount(const QModelIndex &parent) const
{
    return parent.isValid() ? 0 : int(rows_.size());
}

QVariant KeyedList::data(const QModelIndex &index, int role) const
{
    if (!index.isValid() || index.model() != this || index.column() != 0 || index.row() >= rows_.size())
        return {};
    const auto &row = rows_.at(index.row());
    if (role == Key)
        return row.value("key");
    if (role == Item)
        return row;
    return {};
}

QHash<int, QByteArray> KeyedList::roleNames() const
{
    return {{Key, "key"}, {Item, "item"}};
}

void KeyedList::apply(const Wire::Batch &batch)
{
    using Op = Wire::Operation;
    if (applying_ || batch.empty())
        throw Wire::Error("Nested or empty Qt list batch.");
    QScopedValueRollback guard(applying_, true);

    // Build the final snapshot before notifying Qt. Each operation sees the
    // preceding operations, while observers still see the original snapshot.
    auto result = rows_;
    QSet<QString> present;
    for (const auto &row : std::as_const(rows_))
        present.insert(row.value("key").toString());
    bool membershipChanged = false;
    bool replaced = false;
    int moves = 0;
    int from = 0, to = 0;
    for (qsizetype i = 0; i < batch.size(); ++i) {
        const auto &op = batch.at(i);
        const auto reject = [&](const char *reason) {
            throw Wire::Error(QString("Qt list operation %1 at size %2 failed (%3).")
                .arg(i).arg(result.size()).arg(reason).toStdString());
        };
        if (replay_ && (i == 0 ? op.tag != Op::Clear : op.tag != Op::Insert || op.index != i - 1))
            reject("invalid replay");
        if (op.tag != Op::Clear && (op.index < 0 || op.index > result.size() ||
            (op.tag != Op::Insert && op.index == result.size())))
            reject("invalid index");
        switch (op.tag) {
        case Op::Insert:
        case Op::Replace: {
            const auto field = op.item.value("key");
            const auto key = field.toString();
            if (field.typeId() != QMetaType::QString || key.contains(QChar::Null) || !key.isValidUtf16())
                reject("invalid key");
            if (op.tag == Op::Replace) {
                if (result.at(op.index).value("key").toString() != key)
                    reject("replacement changed a key");
                result[op.index] = op.item;
                replaced = true;
            } else {
                if (present.contains(key))
                    reject("duplicate key");
                if (result.size() == INT32_MAX)
                    reject("list full");
                result.insert(op.index, op.item);
                present.insert(key);
                membershipChanged = true;
            }
            break;
        }
        case Op::Remove:
            present.remove(result.takeAt(op.index).value("key").toString());
            membershipChanged = true;
            break;
        case Op::Move:
            if (op.to < 0 || op.to >= result.size())
                reject("invalid move destination");
            if (op.index != op.to) {
                ++moves;
                from = op.index;
                to = op.to;
                result.move(from, to);
            }
            break;
        case Op::Clear:
            result.clear();
            present.clear();
            membershipChanged = true;
            break;
        default:
            reject("unknown operation");
        }
    }

    replay_ = false;
    const auto &first = batch.first();
    if (membershipChanged) {
        if (batch.size() == 1 && first.tag == Op::Insert) {
            beginInsertRows({}, first.index, first.index);
            rows_.swap(result);
            endInsertRows();
        } else if (batch.size() == 1 && first.tag == Op::Remove) {
            beginRemoveRows({}, first.index, first.index);
            rows_.swap(result);
            endRemoveRows();
        } else {
            // Arbitrary changes of membership cannot be represented by a
            // single Qt range. A clear followed by inserts never flashes empty.
            beginResetModel();
            rows_.swap(result);
            endResetModel();
        }
        return;
    }

    if (moves == 1) {
        // Qt takes the destination before removal. The wire uses the final index.
        beginMoveRows({}, from, from, {}, to + (to > from));
        rows_.swap(result);
        endMoveRows();
    } else if (moves > 1) {
        // A permutation is one layout change. Remap persistent indexes by key,
        // including those acquired by layoutAboutToBeChanged handlers.
        QHash<QString, int> positions;
        for (int i = 0; i < result.size(); ++i)
            positions.insert(result.at(i).value("key").toString(), i);
        Q_EMIT layoutAboutToBeChanged();
        const auto before = persistentIndexList();
        QModelIndexList after;
        for (const auto &old : before)
            after.append(index(positions.value(old.data(Key).toString())));
        rows_.swap(result);
        changePersistentIndexList(before, after);
        Q_EMIT layoutChanged();
    } else {
        rows_.swap(result);
    }
    if (replaced) {
        const bool one = batch.size() == 1;
        Q_EMIT dataChanged(index(one ? first.index : 0), index(one ? first.index : rowCount() - 1), {Item});
    }
}

}
