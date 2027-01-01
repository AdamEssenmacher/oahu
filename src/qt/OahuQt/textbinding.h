#pragma once

#include <QPointer>
#include <QQuickItem>
#include <QtQml/qqmlregistration.h>

namespace Oahu {

// Works with Qt Quick TextInput and Controls.TextField through their public
// QML properties. The field owns its text during input method composition.
class TextBinding : public QObject {
    Q_OBJECT
    QML_NAMED_ELEMENT(OahuTextBinding)
    Q_PROPERTY(QQuickItem *field READ field WRITE setField NOTIFY fieldChanged REQUIRED FINAL)
    Q_PROPERTY(QString value READ value WRITE setValue NOTIFY valueChanged REQUIRED FINAL)
    Q_PROPERTY(QString identity READ identity WRITE setIdentity NOTIFY identityChanged FINAL)
public:
    using QObject::QObject;
    QQuickItem *field() const { return field_; }
    QString value() const { return value_; }
    QString identity() const { return identity_; }
    void setField(QQuickItem *field);
    void setValue(const QString &value);
    void setIdentity(const QString &identity);

    Q_SIGNAL void fieldChanged();
    Q_SIGNAL void valueChanged();
    Q_SIGNAL void identityChanged();
    Q_SIGNAL void proposed(QString text);

private:
    QPointer<QQuickItem> field_;
    QString value_;
    QString identity_;
    bool proposing_ = false;
    bool resetting_ = false;
    bool superseded_ = false;
    int before_ = -1;

    bool eventFilter(QObject *, QEvent *event) override;
    bool composing() const;
    void reset();
    void show(int refusedCaret = -1);
    Q_SLOT void edited();
    Q_SLOT void compositionChanged();
};

}
