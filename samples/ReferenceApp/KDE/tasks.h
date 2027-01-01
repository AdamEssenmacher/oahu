#pragma once

#include <keyedlist.h>
#include <QSortFilterProxyModel>
#include <QtQml/qqmlregistration.h>

// Agenda has its own ordering and no mount IDs. Resolve its key against
// the full workspace, even if the task list currently has a filter.
class Tasks : public QSortFilterProxyModel {
    Q_OBJECT
    QML_ELEMENT
    Q_PROPERTY(bool favoritesOnly READ favoritesOnly WRITE setFavoritesOnly NOTIFY favoritesOnlyChanged FINAL)
    Q_PROPERTY(QString search READ search WRITE setSearch NOTIFY searchChanged FINAL)
public:
    Tasks() { setFilterRole(Oahu::KeyedList::Item); }

    bool favoritesOnly() const { return favorites_; }
    QString search() const { return search_; }

    void setFavoritesOnly(bool value)
    {
        if (favorites_ == value)
            return;
        favorites_ = value;
        invalidate();
        Q_EMIT favoritesOnlyChanged();
    }
    void setSearch(const QString &text)
    {
        if (search_ == text)
            return;
        search_ = text;
        invalidate();
        Q_EMIT searchChanged();
    }
    Q_SIGNAL void favoritesOnlyChanged();
    Q_SIGNAL void searchChanged();

    Q_INVOKABLE QString mountId(const QString &key) const
    {
        const auto *source = sourceModel();
        for (int i = 0; source && i < source->rowCount(); ++i) {
            const auto row = source->index(i, 0);
            if (row.data(Oahu::KeyedList::Key).toString() == key)
                return row.data(Oahu::KeyedList::Item).toMap().value("mountId").toString();
        }
        return {};
    }

protected:
    bool filterAcceptsRow(int row, const QModelIndex &parent) const override
    {
        auto task = sourceModel()->index(row, 0, parent).data(Oahu::KeyedList::Item).toMap();
        return (!favorites_ || task.value("isFavorite").toBool()) &&
               task.value("title").toString().contains(search_, Qt::CaseInsensitive);
    }

private:
    bool favorites_ = false;
    QString search_;
};
