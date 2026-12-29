#include "fixtures.h"
#include <cstdio>

using namespace Fixture;

static bool equal(const QVariant &a, const QVariant &b)
{
    if (a.typeId() != b.typeId())
        return false;
    switch (a.typeId()) {
    case QMetaType::Double:
        return std::bit_cast<quint64>(a.toDouble()) == std::bit_cast<quint64>(b.toDouble());
    case QMetaType::QVariantList: {
        const auto x = a.toList(), y = b.toList();
        return std::equal(x.cbegin(), x.cend(), y.cbegin(), y.cend(), equal);
    }
    case QMetaType::QVariantMap: {
        const auto x = a.toMap(), y = b.toMap();
        return x.keys() == y.keys() && std::equal(x.cbegin(), x.cend(), y.cbegin(), equal);
    }
    default:
        return a == b;
    }
}

static void check(const Schema &schema, const QJsonObject &test)
{
    const auto type = test["type"].toString();
    const auto kind = test["kind"].toString();
    const auto bytes = hex(test["hex"]);
    const bool isBatch = type.startsWith("batch<");
    const auto row = isBatch ? type.sliced(6).chopped(1) : QString();
    const auto input = test["value"];

    if (kind != "reject" && (kind != "decode-only" || test.contains("writes"))) {
        try {
            const auto written = isBatch ? encodeBatch(schema, row, batch(schema, row, input))
                                         : encode(schema, type, value(schema, type, input));
            if (kind == "refuse" || written != (test.contains("writes") ? hex(test["writes"]) : bytes))
                throw std::runtime_error("unexpected writer output");
        } catch (const Error &e) {
            if (kind != "refuse" || test["reason"] != e.what())
                throw;
        }
    }
    if (kind == "refuse")
        return;
    const auto expected = kind == "encode-only" ? test["reads"] : input;
    try {
        if (isBatch) {
            const auto actual = decodeBatch(schema, row, bytes);
            if (kind == "reject" || batch(schema, row, expected) != actual)
                throw std::runtime_error("unexpected batch");
        } else {
            const auto actual = decode(schema, type, bytes);
            if (kind == "reject" || !equal(value(schema, type, expected), actual))
                throw std::runtime_error("unexpected value");
        }
    } catch (const Error &e) {
        if (kind != "reject" || test["reason"] != e.what())
            throw;
    }
}

int main(int argc, char **argv)
{
    if (argc != 2)
        return 2;
    const auto file = load(argv[1]);
    const auto schema = declarations(file["types"].toArray());
    const auto vectors = file["vectors"].toArray();
    if (vectors.empty())
        return 1;
    int failed = 0;
    for (const QJsonValue test : vectors) {
        try {
            check(schema, test.toObject());
        } catch (const std::exception &error) {
            std::fprintf(stderr, "%s failed (%s)\n", qPrintable(test["name"].toString()), error.what());
            ++failed;
        }
    }
    if (failed)
        return 1;
    std::printf("PASS %lld Qt wire vectors\n", static_cast<long long>(vectors.size()));
}
