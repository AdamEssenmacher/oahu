#pragma once

#include "model.h"
#include <QPointer>

namespace Oahu {

// A placement borrows its model. Only the C# mount owns the screen.
class Mount : public QObject {
    Q_OBJECT
    QML_NAMED_ELEMENT(OahuMount)
    Q_PROPERTY(QString mountId READ mountId WRITE setMountId NOTIFY mountIdChanged FINAL)
    Q_PROPERTY(QObject *model READ model NOTIFY modelChanged FINAL)
public:
    using QObject::QObject;
    QString mountId() const { return id_; }
    QObject *model() const { return model_; }
    void setMountId(const QString &id);
    static Model *resolve(const QString &id);

    Q_SIGNAL void mountIdChanged();
    Q_SIGNAL void modelChanged();

private:
    QString id_;
    QPointer<Model> model_;
    QMetaObject::Connection detach_;
};

}
