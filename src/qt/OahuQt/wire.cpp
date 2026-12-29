#include "wire.h"
#include <QColor>
#include <QStringDecoder>
#include <QtEndian>
#include <algorithm>
#include <bit>
#include <cmath>

namespace Oahu::Wire {
namespace {

void require(bool valid, const char *reason)
{
    if (!valid)
        throw Error(reason);
}

const Type &declaration(const Schema &schema, QStringView name)
{
    auto it = schema.constFind(name.toString());
    require(it != schema.cend(), "unknown-type");
    return *it;
}

void checkRange(QStringView type, qint64 n)
{
    if (type == u"instant")
        require(n >= -62135596800000LL && n <= 253402300799999LL, "instant-range");
    if (type == u"day")
        require(n >= -719162 && n <= 2932896, "day-range");
    if (type == u"time")
        require(n >= 0 && n < 864000000000LL, "time-range");
}

bool wide(QStringView type)
{
    return type == u"long" || type == u"instant" || type == u"time" || type == u"duration";
}

struct Reader {
    const Schema &schema;
    QByteArrayView rest;

    QByteArrayView take(qsizetype size, const char *reason)
    {
        require(size <= rest.size(), reason);
        auto bytes = rest.first(size);
        rest.slice(size);
        return bytes;
    }

    quint64 varuint()
    {
        quint64 result = 0;
        for (int shift = 0; ; shift += 7) {
            const auto byte = quint8(take(1, "varuint-truncated")[0]);
            if (shift == 63) {
                require(byte < 128, "varuint-too-long");
                require(byte <= 1, "varuint-overflow");
            }
            result |= quint64(byte & 127) << shift;
            if (byte < 128)
                return result;
        }
    }

    int count()
    {
        auto n = varuint();
        require(n <= INT32_MAX, "count-too-large");
        return int(n);
    }

    int index(qsizetype size)
    {
        auto n = varuint();
        require(n < quint64(size), "index-range");
        return int(n);
    }

    QVariant value(QStringView type, int depth = 0)
    {
        if (type.endsWith(u'?')) {
            const auto present = quint8(take(1, "presence-invalid")[0]);
            require(present <= 1, "presence-invalid");
            if (!present)
                return {};
            type.chop(1);
        }
        if (type == u"unit")
            return {};
        if (type == u"varuint")
            return QString::number(varuint());
        if (type == u"count")
            return count();
        if (type == u"bool") {
            const auto byte = quint8(take(1, "bool-or-double-truncated")[0]);
            require(byte <= 1, "bool-invalid");
            return bool(byte);
        }
        if (type == u"int" || type == u"day" || wide(type)) {
            const auto bits = varuint();
            const qint64 n = qint64(bits >> 1) ^ -qint64(bits & 1);
            if (!wide(type))
                require(bits <= UINT32_MAX, "int-overflow");
            checkRange(type, n);
            // A JS Number cannot carry every Int64. Keep this convention even
            // inside records, nullable values, list items and delegate roles.
            if (wide(type))
                return QString::number(n);
            return int(n);
        }
        if (type == u"double") {
            auto bytes = take(8, "bool-or-double-truncated");
            return std::bit_cast<double>(qFromLittleEndian<quint64>(bytes.data()));
        }
        if (type == u"color") {
            auto rgba = take(4, "color-truncated");
            return QColor(quint8(rgba[0]), quint8(rgba[1]), quint8(rgba[2]), quint8(rgba[3]));
        }
        if (type == u"bytes")
            return take(count(), "bytes-length-exceeds-bytes").toByteArray();
        if (type == u"string") {
            auto bytes = take(count(), "string-length-exceeds-bytes");
            QStringDecoder utf8(QStringDecoder::Utf8, QStringDecoder::Flag::Stateless | QStringDecoder::Flag::ConvertInitialBom);
            QString text = utf8(bytes);
            require(!utf8.hasError(), "string-utf8");
            return text;
        }
        if (type.startsWith(u"list<")) {
            const auto n = count();
            require(n <= rest.size(), "list-count-exceeds-bytes");
            QVariantList list;
            for (int i = 0; i < n; ++i)
                list.append(value(type.sliced(5).chopped(1), depth));
            return list;
        }

        const auto &decl = declaration(schema, type);
        if (decl.kind == Type::Enum)
            return decl.members[index(decl.members.size())];
        require(depth < 64, "too-deep");
        QVariantMap result;
        const auto *fields = &decl.fields;
        if (decl.kind == Type::Union) {
            const auto &selected = decl.cases[index(decl.cases.size())];
            result.insert("$case", selected.name);
            fields = &selected.fields;
        }
        for (const auto &field : *fields)
            result.insert(field.name, value(field.type, depth + 1));
        return result;
    }

    void end() const { require(rest.empty(), "leftover-bytes"); }
};

// QString::toUtf8 substitutes '?' for a lone surrogate. The wire format uses
// U+FFFD for each such code unit and preserves valid pairs without normalization.
QByteArray utf8(QString text)
{
    if (!text.isValidUtf16()) {
        for (qsizetype i = 0; i < text.size(); ++i) {
            if (text.at(i).isHighSurrogate() && i + 1 < text.size() && text.at(i + 1).isLowSurrogate())
                ++i;
            else if (text.at(i).isSurrogate())
                text[i] = QChar::ReplacementCharacter;
        }
    }
    return text.toUtf8();
}

QString string(const QVariant &v)
{
    require(v.typeId() == QMetaType::QString, "expected-string");
    return v.toString();
}

double number(const QVariant &v)
{
    require(v.typeId() == QMetaType::Int || v.typeId() == QMetaType::Double, "expected-number");
    return v.toDouble();
}

struct Writer {
    const Schema &schema;
    QByteArray data;

    void append(QByteArrayView bytes)
    {
        require(bytes.size() <= INT32_MAX - data.size(), "message-too-large");
        data.append(bytes);
    }

    void varuint(quint64 n)
    {
        char bytes[10];
        int length = 0;
        while (n >= 128) {
            bytes[length++] = char(128 | (n & 127));
            n >>= 7;
        }
        bytes[length++] = char(n);
        append({bytes, length});
    }

    void count(qsizetype size)
    {
        require(size >= 0, "negative-count");
        require(size <= INT32_MAX, "count-too-large");
        varuint(size);
    }

    void value(QStringView type, const QVariant &v, int depth = 0)
    {
        if (type.endsWith(u'?')) {
            const bool present = v.isValid() && v.typeId() != QMetaType::Nullptr;
            varuint(present);
            if (!present)
                return;
            type.chop(1);
        }
        if (type == u"unit") {
            require(!v.isValid(), "expected-unit");
        } else if (type == u"varuint") {
            const auto text = string(v);
            bool ok;
            const auto n = text.toULongLong(&ok);
            require(ok && text == QString::number(n), "expected-varuint");
            varuint(n);
        } else if (type == u"bool") {
            require(v.typeId() == QMetaType::Bool, "expected-bool");
            varuint(v.toBool());
        } else if (type == u"int" || type == u"day" || type == u"count" || wide(type)) {
            qint64 n;
            if (wide(type)) {
                const auto text = string(v);
                bool ok;
                n = text.toLongLong(&ok);
                require(ok && text == QString::number(n), "expected-decimal-int64");
            } else {
                const double d = number(v);
                require(d >= INT32_MIN && d <= INT32_MAX && std::trunc(d) == d, "int-overflow");
                n = qint64(d);
            }
            checkRange(type, n);
            if (type == u"count")
                count(n);
            else
                varuint((quint64(n) << 1) ^ quint64(n >> 63));
        } else if (type == u"double") {
            auto bits = qToLittleEndian(std::bit_cast<quint64>(number(v)));
            append({reinterpret_cast<const char *>(&bits), 8});
        } else if (type == u"color") {
            const auto c = v.value<QColor>();
            require(c.isValid(), "expected-color");
            const char rgba[] = {char(c.red()), char(c.green()), char(c.blue()), char(c.alpha())};
            append({rgba, 4});
        } else if (type == u"string" || type == u"bytes") {
            require(type == u"string" || v.typeId() == QMetaType::QByteArray, "expected-bytes");
            const auto bytes = type == u"string" ? utf8(string(v)) : v.toByteArray();
            count(bytes.size());
            append(bytes);
        } else if (type.startsWith(u"list<")) {
            require(v.typeId() == QMetaType::QVariantList, "expected-list");
            const auto list = v.toList();
            count(list.size());
            for (const auto &item : list)
                value(type.sliced(5).chopped(1), item, depth);
        } else {
            const auto &decl = declaration(schema, type);
            if (decl.kind == Type::Enum) {
                const auto index = decl.members.indexOf(string(v));
                require(index >= 0, "undeclared-enum");
                return varuint(index);
            }
            require(depth < 64, "too-deep");
            require(v.typeId() == QMetaType::QVariantMap, "expected-record");
            const auto map = v.toMap();
            const auto *fields = &decl.fields;
            if (decl.kind == Type::Union) {
                const auto name = string(map.value("$case"));
                auto it = std::find_if(decl.cases.begin(), decl.cases.end(),
                    [&](const Case &c) { return c.name == name; });
                require(it != decl.cases.end(), "undeclared-case");
                varuint(it - decl.cases.begin());
                fields = &it->fields;
            }
            for (const auto &field : *fields) {
                require(map.contains(field.name), "missing-field");
                value(field.type, map.value(field.name), depth + 1);
            }
        }
    }
};

}

QVariant decode(const Schema &schema, QStringView type, QByteArrayView bytes)
{
    Reader reader{schema, bytes};
    auto result = reader.value(type);
    reader.end();
    return result;
}

QByteArray encode(const Schema &schema, QStringView type, const QVariant &value)
{
    Writer writer{schema, {}};
    writer.value(type, value);
    return writer.data;
}

Batch decodeBatch(const Schema &schema, QStringView row, QByteArrayView bytes)
{
    Reader reader{schema, bytes};
    auto n = reader.count();
    require(n > 0, "batch-empty");
    require(n <= reader.rest.size(), "batch-count-exceeds-bytes");
    Batch batch;
    for (int i = 0; i < n; ++i) {
        auto tag = reader.varuint();
        require(tag <= Operation::Clear, "tag-range");
        Operation op{Operation::Tag(tag)};
        if (op.tag != Operation::Clear)
            op.index = reader.count();
        if (op.tag == Operation::Move)
            op.to = reader.count();
        if (op.tag == Operation::Insert || op.tag == Operation::Replace)
            op.item = reader.value(row).toMap();
        batch.append(op);
    }
    reader.end();
    return batch;
}

QByteArray encodeBatch(const Schema &schema, QStringView row, const Batch &batch)
{
    Writer writer{schema, {}};
    require(!batch.empty(), "empty-batch");
    writer.count(batch.size());
    for (const auto &op : batch) {
        require(op.tag >= Operation::Insert && op.tag <= Operation::Clear, "tag-range");
        writer.varuint(op.tag);
        if (op.tag != Operation::Clear)
            writer.count(op.index);
        if (op.tag == Operation::Move)
            writer.count(op.to);
        if (op.tag == Operation::Insert || op.tag == Operation::Replace) {
            const auto key = string(op.item.value("key"));
            require(key.isValidUtf16() && !key.contains(QChar::Null), "row-key");
            writer.value(row, op.item);
        }
    }
    return writer.data;
}

}
