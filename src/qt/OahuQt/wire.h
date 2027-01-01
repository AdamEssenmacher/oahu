#pragma once

#include <QVariant>
#include <QByteArrayView>
#include <stdexcept>

namespace Oahu::Wire {

// The generated table contains names, never pointers into itself. Recursive
// records and forward references therefore use the same representation.
struct Field { QString name, type; };
struct Case { QString name; QList<Field> fields; };
struct Type {
    enum Kind { Record, Enum, Union } kind;
    QList<Field> fields;
    QStringList members;
    QList<Case> cases;
};
using Schema = QHash<QString, Type>;

struct Operation {
    enum Tag { Insert, Remove, Move, Replace, Clear } tag;
    int index = 0;
    int to = 0;
    QVariantMap item;
    bool operator==(const Operation &) const = default;
};
using Batch = QList<Operation>;

struct Error : std::runtime_error { using std::runtime_error::runtime_error; };

// Each call consumes or produces exactly one message. No view escapes a read
// and a failed write never exposes a partial message to the host.
QVariant decode(const Schema &schema, QStringView type, QByteArrayView bytes);
QByteArray encode(const Schema &schema, QStringView type, const QVariant &value);
Batch decodeBatch(const Schema &schema, QStringView row, QByteArrayView bytes);
QByteArray encodeBatch(const Schema &schema, QStringView row, const Batch &batch);

}
