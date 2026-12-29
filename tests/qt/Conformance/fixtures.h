#pragma once
#include <wire.h>
#include <QColor>
#include <QFile>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <bit>

namespace Fixture {

using namespace Oahu::Wire;

inline QJsonObject load(const QString &path)
{
    QFile file(path);
    if (!file.open(QIODevice::ReadOnly))
        qFatal("Cannot read %s", qPrintable(path));
    auto obj = QJsonDocument::fromJson(file.readAll()).object();
    if (obj.empty())
        qFatal("Invalid fixture %s", qPrintable(path));
    return obj;
}

inline QByteArray hex(QJsonValue input)
{
    return QByteArray::fromHex(input.toString().toLatin1());
}

inline QString property(QString name)
{
    name[0] = name.at(0).toLower();
    return name;
}

inline QList<Field> fields(QJsonValue input)
{
    QList<Field> result;
    for (const QJsonValue field : input.toArray())
        result.append({property(field["name"].toString()), field["type"].toString()});
    return result;
}

inline Schema declarations(QJsonArray types)
{
    Schema schema;
    for (const QJsonValue entry : types) {
        Type type{};
        if (entry["record"].isArray()) {
            type.kind = Type::Record;
            type.fields = fields(entry["record"]);
        } else if (entry["enum"].isArray()) {
            type.kind = Type::Enum;
            for (const QJsonValue name : entry["enum"].toArray())
                type.members.append(name.toString());
        } else {
            type.kind = Type::Union;
            for (const QJsonValue c : entry["union"].toArray())
                type.cases.append({c["name"].toString(), fields(c["fields"])});
        }
        schema.insert(entry["name"].toString(), type);
    }
    return schema;
}

// Convert the fixture's JSON notation independently of the wire reader.
inline QVariant value(const Schema &schema, QString type, QJsonValue input)
{
    if (input.isNull())
        return {};
    if (type.endsWith('?'))
        type.chop(1);
    if (type == "double")
        return std::bit_cast<double>(input.toString().toULongLong(nullptr, 16));
    if (type == "bytes")
        return hex(input);
    if (type == "color")
        return QColor(input["red"].toInt(), input["green"].toInt(), input["blue"].toInt(), input["alpha"].toInt());
    if (type == "string" && input.isArray()) {
        QString text;
        for (const QJsonValue unit : input.toArray())
            text.append(QChar(unit.toInt()));
        return text;
    }
    if (input.isDouble())
        return input.toInt();
    if (input.isArray()) {
        QVariantList items;
        for (const QJsonValue item : input.toArray())
            items.append(value(schema, type.sliced(5).chopped(1), item));
        return items;
    }
    if (!input.isObject())
        return input.toVariant();

    QVariantMap result;
    const auto decl = schema.value(type);
    auto members = decl.fields;
    if (decl.kind == Type::Union) {
        const auto name = input.toObject().keys().first();
        result["$case"] = name;
        input = input[name];
        for (const auto &c : decl.cases)
            if (c.name == name)
                members = c.fields;
    }
    for (const auto &name : input.toObject().keys()) {
        const auto key = property(name);
        auto field = std::find_if(members.cbegin(), members.cend(), [&](const Field &f) { return f.name == key; });
        if (field == members.cend())
            qFatal("Unexpected fixture field %s", qPrintable(name));
        result[key] = value(schema, field->type, input[name]);
    }
    return result;
}

inline Batch batch(const Schema &schema, const QString &row, QJsonValue input)
{
    Batch result;
    for (const QJsonValue entry : input.toArray()) {
        const auto tag = entry.toObject().keys().first();
        const auto args = entry[tag];
        if (tag == "clear")
            result.append(Operation{Operation::Clear});
        else if (tag == "move")
            result.append(Operation{Operation::Move, args["from"].toInt(), args["to"].toInt()});
        else if (tag == "remove")
            result.append(Operation{Operation::Remove, args["index"].toInt()});
        else if (tag == "insert" || tag == "replace")
            result.append(Operation{tag == "insert" ? Operation::Insert : Operation::Replace,
                args["index"].toInt(), 0, value(schema, row, args["item"]).toMap()});
        else
            qFatal("Unexpected operation");
    }
    return result;
}

}
