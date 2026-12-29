#include <wire.h>
#include <QFile>
#include <QJsonArray>
#include <QJsonDocument>
#include <QJsonObject>
#include <cstdio>

int main(int argc, char **argv)
{
    if (argc != 2)
        return 2;
    QFile file(argv[1]);
    if (!file.open(QIODevice::ReadOnly))
        return 2;
    const auto vectors = QJsonDocument::fromJson(file.readAll()).object()["vectors"].toArray();
    int checked = 0;
    for (const auto &entry : vectors) {
        const auto test = entry.toObject();
        if (test["type"] != "int")
            continue;
        const auto bytes = QByteArray::fromHex(test["hex"].toString().toLatin1());
        const auto value = Oahu::Wire::readInt({reinterpret_cast<const uint8_t *>(bytes.constData()), size_t(bytes.size())});
        const auto expected = test["kind"] == "reject" ? std::nullopt : std::optional(test["value"].toInt());
        if (value != expected) {
            std::fprintf(stderr, "Failed Qt integer vector %s\n", qPrintable(test["name"].toString()));
            return 1;
        }
        ++checked;
    }
    if (checked == 0)
        return 1;
    std::printf("PASS %d Qt integer vectors\n", checked);
}
