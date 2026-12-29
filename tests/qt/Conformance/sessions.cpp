#include "SessionViewModel.h"
#include "fixtures.h"
#include <preview.h>
#include <QAbstractItemModelTester>
#include <QCoreApplication>
#include <QScopedValueRollback>
#include <QSignalSpy>
#include <cstdio>

using namespace Fixture;
using OahuGenerated::SessionViewModel;
using Oahu::KeyedList;

#define CHECK(condition) do { if (!(condition)) qFatal("%s:%d failed %s", __FILE__, __LINE__, #condition); } while (false)

namespace {

class Player {
    SessionViewModel model;
    QAbstractItemModelTester tester{model.entries(), QAbstractItemModelTester::FailureReportingMode::Fatal};
    QJsonArray steps;
    int next = 0;
    int inside = -1;
    QString fault;
    QList<QByteArray> expected[2];
    bool collecting[2]{};

    QJsonValue peek() const { return steps.at(next); }

    QJsonValue take(const QString &action)
    {
        auto step = peek();
        if (step["step"].toInt(-1) != next || step["action"] != action || step["inside"].toInt(-1) != inside)
            qFatal("Unexpected %s inside %d at step %d", qPrintable(action), inside, next);
        ++next;
        return step;
    }

    bool nested() const
    {
        return next < steps.size() && inside >= 0 && peek()["inside"].toInt(-1) == inside;
    }

    void event(int stream, const QByteArray &bytes)
    {
        auto &pending = expected[stream - 2];
        CHECK(collecting[stream - 2] && !pending.empty() && pending.takeFirst() == bytes);
        // Make any nested call before returning to the message's sender.
        while (nested())
            call();
    }

    void message()
    {
        const auto step = take("message");
        QScopedValueRollback current(inside, next - 1);
        const auto stream = step["stream"].toInt();
        const auto bytes = hex(step["hex"]);
        if (stream == 2 || stream == 3)
            expected[stream - 2].append(bytes);
        model.deliver(stream, reinterpret_cast<const uint8_t *>(bytes.constData()), int(bytes.size()));
        CHECK(!nested());
        CHECK(fault.isEmpty() == step["refused"].isUndefined());
        if (!fault.isEmpty()) {
            CHECK(step["refused"]["operation"].toInt(-1) == 1);
            CHECK(fault.contains("operation 1 at size 3") && fault.contains("duplicate key"));
        }
        switch (stream) {
        case 0:
            CHECK(encode(model.schema(), u"Reading", model.level()) == bytes);
            break;
        case 1:
            CHECK(encode(model.schema(), u"string", model.title()) == bytes);
            break;
        case 2:
        case 3:
            CHECK(!collecting[stream - 2] || expected[stream - 2].empty());
            break;
        case 4: {
            const auto rows = step["rows"].toArray();
            CHECK(model.entries()->rowCount() == rows.size());
            for (int i = 0; i < rows.size(); ++i) {
                auto index = model.entries()->index(i, 0);
                CHECK(index.data(KeyedList::Item) == value(model.schema(), "Entry", rows.at(i)));
                CHECK(index.data(KeyedList::Key).toString() == rows.at(i)["Key"].toString());
            }
            break;
        }
        default:
            qFatal("Unexpected stream");
        }
    }

    void call()
    {
        const auto before = next;
        const auto step = peek();
        const auto argument = step["value"];
        switch (step["member"].toInt(-1)) {
        case 0: model.editTitle(argument.toString()); break;
        case 1: model.reset(); break;
        case 2: model.choose(value(model.schema(), "Shade?", argument)); break;
        case 3: model.load(value(model.schema(), "Query", argument).toMap()); break;
        case 4: model.fail(); break;
        default: qFatal("Unexpected member");
        }
        CHECK(before < next);
    }

    void portCall(const QString &action, int number, QByteArrayView bytes = {})
    {
        const auto step = take(action);
        CHECK(step["direction"] == "to-csharp");
        CHECK(step[action == "call" ? "member" : "stream"].toInt(-1) == number);
        if (action == "call")
            CHECK(hex(step["hex"]) == bytes);
        QScopedValueRollback current(inside, next - 1);
        while (nested())
            message();
    }

public:
    void play(const QString &path)
    {
        const auto file = load(path);
        CHECK(file["format"].toInt() == 1 && file["contract"] == model.contractName);
        CHECK(file["hash"].toString() == QString::number(model.contractHash, 16).rightJustified(16, '0'));
        steps = file["steps"].toArray();

        QObject::connect(&model, &SessionViewModel::notices, &model, [this](const QVariantMap &notice) {
            event(2, encode(model.schema(), u"Notice", notice));
        });
        QObject::connect(&model, &SessionViewModel::pings, &model, [this] { event(3, {}); });
        OahuPort port{};
        port.context = this;
        port.subscribe = [](void *p, int stream) { static_cast<Player *>(p)->portCall("subscribe", stream); };
        port.unsubscribe = [](void *p, int stream) { static_cast<Player *>(p)->portCall("unsubscribe", stream); };
        port.run = [](void *p, int member, const uint8_t *data, int size) {
            static_cast<Player *>(p)->portCall("call", member, {reinterpret_cast<const char *>(data), size});
        };
        port.fault = [](void *p, const char *error) {
            auto &message = static_cast<Player *>(p)->fault;
            CHECK(message.isEmpty());
            message = error;
        };
        CHECK(model.connectPort(port));
        while (next < steps.size()) {
            const auto action = peek()["action"].toString();
            if (action == "call") {
                call();
            } else if (action == "message") {
                message();
            } else if (action == "change") {
                take("change");
            } else if (action == "collect") {
                const int stream = take("collect")["stream"].toInt();
                CHECK(stream == 2 || stream == 3);
                collecting[stream - 2] = true;
                if (stream == 2)
                    model.collectNotices();
                else
                    model.collectPings();
                CHECK(expected[stream - 2].empty());
            } else if (action == "close") {
                take("close");
                QScopedValueRollback current(inside, next - 1);
                model.closeWindow();
                CHECK(next == steps.size());
            } else {
                qFatal("Unconsumed step %d", next);
            }
        }
        CHECK(expected[0].empty() && expected[1].empty());
        std::printf("PASS Qt %s (%d steps)\n", qPrintable(file["session"].toString()), next);
    }
};

// A returning fault sink makes the model's behavior after a fault observable.
// The managed host terminates on the first fault.
struct TestPort {
    SessionViewModel model;
    QHash<int, QByteArray> replay;
    QStringList faults;
    QList<int64_t> calls, cancellations;

    bool open()
    {
        OahuPort port{};
        port.context = this;
        port.subscribe = [](void *p, int stream) {
            auto &self = *static_cast<TestPort *>(p);
            if (self.replay.contains(stream)) {
                const auto bytes = self.replay.value(stream);
                self.model.deliver(stream, reinterpret_cast<const uint8_t *>(bytes.constData()), int(bytes.size()));
            }
        };
        port.unsubscribe = [](void *, int) {};
        port.fault = [](void *p, const char *message) { static_cast<TestPort *>(p)->faults.append(message); };
        port.run = [](void *, int, const uint8_t *, int) { qFatal("Invalid call crossed the port"); };
        port.runAwaited = [](void *p, int member, int64_t call, const uint8_t *, int) {
            CHECK(member == 3);
            static_cast<TestPort *>(p)->calls.append(call);
            return 0;
        };
        port.cancel = [](void *p, int64_t call) { static_cast<TestPort *>(p)->cancellations.append(call); };
        return model.connectPort(port);
    }
};

void checkPort(const QString &path)
{
    QHash<int, QByteArray> replay;
    const auto steps = load(path)["steps"].toArray();
    for (const QJsonValue step : steps) {
        if (step["action"] == "message" && step["inside"].isDouble() && steps.at(step["inside"].toInt())["action"] == "subscribe")
            replay.insert(step["stream"].toInt(), hex(step["hex"]));
    }
    // Replay the session's state, editable and list with the same native port
    // used by generated catalogs. Member 0 edits stream 1.
    Oahu::PreviewEntry<SessionViewModel> entry{"session", "Session", {}, {{0, 1}}};
    for (auto it = replay.cbegin(); it != replay.cend(); ++it)
        entry.captures.insert(it.key(), it.value().toBase64());
    auto preview = entry.model();
    CHECK(encode(preview->schema(), u"Reading", preview->level()) == replay.value(0));
    CHECK(preview->entries()->rowCount() == 2);
    CHECK(preview->entries()->index(0, 0).data(KeyedList::Key) == "a");
    QSignalSpy pings(preview.get(), &SessionViewModel::pings);
    preview->collectPings();
    preview->reset();
    CHECK(pings.empty());
    preview->editTitle("  preview  ");
    CHECK(preview->title() == "  preview  " && entry.model()->title() == "untitled");
    CHECK(preview->awaitLoad({{"text", "test"}, {"limit", 2}}).isEmpty());
    std::puts("PASS native Qt preview of session values, list replay, edits and calls");

    TestPort missing;
    CHECK(!missing.open() && missing.faults.size() == 1);

    TestPort invalid;
    invalid.replay = replay;
    CHECK(invalid.open());
    const auto title = invalid.model.title();
    const uint8_t trailing[] = {0, 1};
    invalid.model.deliver(1, trailing, 2);
    CHECK(invalid.model.title() == title && invalid.faults == QStringList{"leftover-bytes"});
    invalid.model.reset();
    invalid.model.deliver(1, nullptr, 1);
    CHECK(invalid.faults.size() == 1);

    TestPort badArgument;
    badArgument.replay = replay;
    CHECK(badArgument.open());
    badArgument.model.choose(QString("Missing"));
    CHECK(badArgument.faults == QStringList{"undeclared-enum"});

    TestPort pending;
    pending.replay = replay;
    CHECK(pending.open());
    QSignalSpy completions(&pending.model, &SessionViewModel::completed);
    const QVariantMap query{{"text", "test"}, {"limit", 2}};
    const auto a = pending.model.awaitLoad(query);
    const auto b = pending.model.awaitLoad(query);
    CHECK(!a.isEmpty() && a != b && pending.calls.size() == 2);
    pending.model.cancelCall("0" + a);
    pending.model.cancelCall(a);
    pending.model.cancelCall(a);
    CHECK(completions.empty() && pending.cancellations == QList<int64_t>{pending.calls.first()});
    pending.model.complete(pending.calls.last());
    pending.model.complete(pending.calls.first());
    pending.model.cancelCall(b);
    CHECK(completions.size() == 2 && completions[0][0] == b && completions[1][0] == a);
    CHECK(pending.faults.empty() && pending.cancellations.size() == 1);
    pending.model.complete(pending.calls.first());
    CHECK(pending.faults.size() == 1 && completions.size() == 2);
    pending.model.closeWindow();
}

void checkRows()
{
    using Op = Operation;
    KeyedList rows;
    QAbstractItemModelTester tester(&rows, QAbstractItemModelTester::FailureReportingMode::Fatal);
    QSignalSpy inserted(&rows, &QAbstractItemModel::rowsAboutToBeInserted);
    QSignalSpy removed(&rows, &QAbstractItemModel::rowsAboutToBeRemoved);
    QSignalSpy changed(&rows, &QAbstractItemModel::dataChanged);
    QSignalSpy moved(&rows, &QAbstractItemModel::rowsMoved);
    QSignalSpy reset(&rows, &QAbstractItemModel::modelAboutToBeReset);

    const Op a{Op::Insert, 0, 0, {{"key", "a"}}};
    const Op b{Op::Insert, 1, 0, {{"key", "b"}}};
    auto refuse = [&](const Batch &batch) {
        try {
            rows.apply(batch);
            qFatal("An invalid batch was accepted");
        } catch (const Error &) {
            CHECK(inserted.empty() && removed.empty() && changed.empty() && moved.empty() && reset.empty());
        }
    };
    refuse({a});
    refuse({{Op::Clear}, a, {Op::Clear}});
    rows.apply({{Op::Clear}, a, b});
    CHECK(reset.size() == 1 && inserted.empty());
    reset.clear();
    QPersistentModelIndex identity(rows.index(0));
    rows.apply({{Op::Move, 0, 1}});
    CHECK(identity.row() == 1 && identity.data(KeyedList::Key) == "a");
    rows.apply({{Op::Move, 1, 0}, {Op::Move, 0, 0}, {Op::Replace, 0, 0, {{"key", "a"}, {"text", "new"}}}});
    CHECK(identity.row() == 0 && identity.data(KeyedList::Item).toMap()["text"] == "new");
    CHECK(moved.size() == 2 && changed.size() == 1 && reset.empty());
    moved.clear();
    changed.clear();

    const Op valid{Op::Insert, 2, 0, {{"key", "c"}}};
    refuse({valid, a});
    refuse({valid, {Op::Remove, 3}});
    refuse({valid, {Op::Move, 1, 3}});
    refuse({valid, {Op::Replace, 1, 0, {{"key", "other"}}}});
    CHECK(identity.row() == 0 && identity.data(KeyedList::Key) == "a" && rows.rowCount() == 2);

    int updates = 0;
    QObject::connect(&rows, &QAbstractItemModel::modelReset, &rows, [&] {
        ++updates;
        CHECK(rows.rowCount() == 3 && rows.index(2).data(KeyedList::Key) == "c");
    });
    rows.apply({{Op::Clear}, a, b, valid});
    CHECK(updates == 1 && inserted.empty() && removed.empty());
    QPersistentModelIndex c(rows.index(2));
    QSignalSpy layout(&rows, &QAbstractItemModel::layoutChanged);
    rows.apply({{Op::Move, 2, 1}, {Op::Move, 1, 0}});
    CHECK(layout.size() == 1 && moved.empty());
    CHECK(c.row() == 0 && c.data(KeyedList::Key) == "c");
}

void checkEvents()
{
    Oahu::Events events;
    for (int i = 0; i < 65; ++i)
        events.push(i);
    int next = 1;
    events.collect([&](const QVariant &value) {
        CHECK(value.toInt() == next++);
        if (value.toInt() == 1)
            events.push(65);
    });
    CHECK(next == 66);
}

}

int main(int argc, char **argv)
{
    QCoreApplication app(argc, argv);
    if (argc < 2)
        return 2;
    for (int i = 1; i < argc; ++i)
        Player().play(argv[i]);
    checkPort(argv[1]);
    std::puts("PASS Qt replay, message and argument faults, cancellation and out-of-order completions");
    checkRows();
    checkEvents();
    std::puts("PASS Qt move identity, atomic batch rejection and bounded event collection");
}
