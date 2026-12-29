#pragma once

#include "wire.h"
#include <QAbstractListModel>

namespace Oahu {

class KeyedList final : public QAbstractListModel {
public:
    enum Role { Key = Qt::UserRole, Item };
    using QAbstractListModel::QAbstractListModel;

    int rowCount(const QModelIndex &parent = {}) const override;
    QVariant data(const QModelIndex &index, int role) const override;
    QHash<int, QByteArray> roleNames() const override;
    void apply(const Wire::Batch &batch);

private:
    QList<QVariantMap> rows_;
    bool replay_ = true;
    bool applying_ = false;
};

}
