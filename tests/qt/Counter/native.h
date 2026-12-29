#pragma once

#include <QObject>
#include <QtQml/qqmlregistration.h>

// Native comparison for the same typed QML, with no .NET runtime or Oahu code.
class CounterViewModel : public QObject {
    Q_OBJECT
    QML_ELEMENT
    QML_UNCREATABLE("Provided by the application")
    Q_PROPERTY(int count READ count NOTIFY countChanged FINAL)

public:
    int count() const { return count_; }
    Q_INVOKABLE void increment() { ++count_; Q_EMIT countChanged(); }
    Q_INVOKABLE void reset() { count_ = 41; Q_EMIT countChanged(); }
    Q_SIGNAL void countChanged();

private:
    int count_ = 41;
};
