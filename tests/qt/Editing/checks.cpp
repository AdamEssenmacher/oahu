#include "EditorViewModel.h"
#include <mount.h>
#include <textbinding.h>
#include <QGuiApplication>
#include <QInputMethodEvent>
#include <QQuickWindow>
#include <QSignalSpy>
#include <QTest>
#include <QTimer>
#include <cstdio>

namespace {
using OahuGenerated::EditorViewModel;

#define CHECK(test) do { if (!(test)) { \
    std::fprintf(stderr, "Editing check failed at line %d: %s\n", __LINE__, #test); return false; \
} } while (false)

QQuickItem *find(QQuickItem *item, const QString &name)
{
    if (item->objectName() == name && item->isVisible())
        return item;
    for (auto *child : item->childItems())
        if (auto *found = find(child, name))
            return found;
    return nullptr;
}

bool click(QQuickWindow *window, const QString &name)
{
    auto *button = find(window->contentItem(), name);
    if (!button)
        return false;
    QTest::mouseClick(window, Qt::LeftButton, Qt::NoModifier,
                      button->mapToScene(button->boundingRect().center()).toPoint());
    return true;
}

void preedit(QQuickItem *field, const QString &text)
{
    QInputMethodEvent event(text, {});
    QCoreApplication::sendEvent(field, &event);
}

void commit(QQuickItem *field, const QString &text)
{
    QInputMethodEvent event;
    event.setCommitString(text);
    QCoreApplication::sendEvent(field, &event);
}

bool titleChecks(QQuickWindow *window, EditorViewModel *editor)
{
    auto *field = find(window->contentItem(), "title");
    CHECK(field);
    const auto text = [field] { return field->property("text").toString(); };
    const auto cursor = [field] { return field->property("cursorPosition").toInt(); };
    const auto composing = [field] { return field->property("inputMethodComposing").toBool(); };
    auto *binding = field->findChild<Oahu::TextBinding *>();
    CHECK(binding);
    QSignalSpy proposals(binding, &Oahu::TextBinding::proposed);
    field->forceActiveFocus();
    CHECK(text() == "PLAN");
    field->setProperty("cursorPosition", 2);
    QTest::keyClick(window, 'x');
    CHECK(text() == "PLXAN" && editor->title() == text() && cursor() == 3);
    QTest::keyClick(window, '!');
    CHECK(text() == "PLXAN" && cursor() == 3 && proposals.size() == 2);

    // Select AN backwards. A prefix added by C# moves both endpoints.
    CHECK(QMetaObject::invokeMethod(field, "select", Q_ARG(int, 5), Q_ARG(int, 3)));
    editor->replaceTitle("🧑‍💻PLXAN");
    CHECK(field->property("selectedText") == "AN" && cursor() == text().size() - 2);
    CHECK(proposals.size() == 2);
    QTest::keyClick(window, '!');
    CHECK(text() == "🧑‍💻PLXAN" && cursor() == text().size());
    editor->replaceTitle("AB");
    field->setProperty("cursorPosition", 1);
    preedit(field, "ni");
    CHECK(composing() && proposals.size() == 3 && editor->title() == "AB");
    commit(field, "é");
    CHECK(QTest::qWaitFor([&] { return !composing() && text() == "AÉB"; }));
    CHECK(editor->title() == text() && proposals.size() == 4 && cursor() == 2);

    preedit(field, "ka");
    editor->replaceTitle("REMOTE");
    QCoreApplication::processEvents();
    CHECK(composing() && text() == "AÉB" && field->property("preeditText") == "ka");
    preedit(field, "");
    CHECK(QTest::qWaitFor([&] { return text() == "REMOTE"; }));
    CHECK(proposals.size() == 4);
    preedit(field, "ta");
    editor->replaceTitle("NEW");
    commit(field, "た");
    CHECK(QTest::qWaitFor([&] { return text() == "NEW" && !composing(); }));
    CHECK(editor->title() == "NEW" && proposals.size() == 4);
    // A rapid key immediately after a cancelled composition must be
    // applied to the model's new text, with no intermediate stale proposal.
    field->setProperty("cursorPosition", 3);
    preedit(field, "ka");
    editor->replaceTitle("RENEW");
    preedit(field, "");
    QTest::keyClick(window, 's');
    CHECK(text() == "RENEWS" && editor->title() == text() && proposals.size() == 5);
    std::puts("PASS transformed and refused keys, reversed selection, IME commit and external update");
    return true;
}

bool rowChecks(QQuickWindow *window, EditorViewModel *editor)
{
    auto *list = find(window->contentItem(), "lines");
    CHECK(list);
    QPointer<QQuickItem> row = find(list, "line-0");
    CHECK(row);
    auto *model = editor->lines();
    const auto value = [model](int i) { return model->index(i, 0).data(Oahu::KeyedList::Item).toMap()["text"]; };
    row->forceActiveFocus();
    row->setProperty("cursorPosition", 3);
    QTest::keyClick(window, 'a');
    CHECK(row->property("text") == "ROWA 0" && value(0) == "ROWA 0");
    QTest::keyClick(window, '!');
    CHECK(row->property("text") == "ROWA 0" && row->property("cursorPosition") == 4);
    preedit(row, "mo");
    editor->moveFirst();
    CHECK(QTest::qWaitFor([&] { return row && row->parentItem()->property("index") == 1; }));
    CHECK(row == find(list, "line-0") && row->hasActiveFocus() && row->property("preeditText") == "mo");
    commit(row, "b");
    CHECK(QTest::qWaitFor([&] { return value(1) == "ROWAB 0" && row->property("text") == "ROWAB 0"; }));
    CHECK(value(0) == "ROW 1");
    std::puts("PASS row key, focus and input method composition survived a move");

    // Scroll by more than a screen twice, allowing the first set of
    // delegates to enter the pool before the next set is requested.
    find(window->contentItem(), "title")->forceActiveFocus();
    list->setProperty("contentY", 44 * 15);
    CHECK(QTest::qWaitFor([&] { return find(list, "line-15") != nullptr; }));
    list->setProperty("contentY", 44 * 35);
    CHECK(QTest::qWaitFor([&] { return find(list, "line-35") != nullptr; }));
    QQuickItem *reused = nullptr;
    int index = 35;
    for (; index < 39; ++index) {
        auto *candidate = find(list, QString("line-%1").arg(index));
        if (candidate && candidate->parentItem()->property("reuses").toInt() > 0) {
            reused = candidate;
            break;
        }
    }
    CHECK(reused && reused->property("text") == value(index));
    CHECK(!reused->property("inputMethodComposing").toBool() && !reused->property("canUndo").toBool());
    reused->forceActiveFocus();
    reused->setProperty("cursorPosition", 0);
    QTest::keyClick(window, 'z');
    QTest::keyClick(window, '!');
    CHECK(value(index) == QString("ZROW %1").arg(index) && reused->property("text") == value(index));
    CHECK(reused->property("cursorPosition") == 1 && value(1) == "ROWAB 0");
    std::puts("PASS typed into a recycled delegate and updated only the new key");
    return true;
}

bool exercise()
{
    auto *window = qobject_cast<QQuickWindow *>(QGuiApplication::topLevelWindows().value(0));
    CHECK(window && QTest::qWaitForWindowExposed(window));
    auto *placement = window->findChild<Oahu::Mount *>("placement");
    CHECK(placement && !placement->model());
    CHECK(click(window, "open"));
    CHECK(QTest::qWaitFor([&] { return find(window->contentItem(), "line-0") != nullptr; }));
    QPointer<EditorViewModel> editor = qobject_cast<EditorViewModel *>(placement->model());
    const auto id = placement->mountId();
    CHECK(editor && id.toLongLong() > (1LL << 53) && Oahu::Mount::resolve(id) == editor);
    CHECK(!Oahu::Mount::resolve("0" + id) && !Oahu::Mount::resolve("-1"));
    CHECK(QGuiApplication::topLevelWindows().size() == 1);
    Oahu::Mount retained;
    retained.setMountId(id);
    QSignalSpy detached(&retained, &Oahu::Mount::modelChanged);
    CHECK(retained.model() == editor);
    CHECK(titleChecks(window, editor));
    CHECK(rowChecks(window, editor));

    CHECK(click(window, "back"));
    CHECK(!Oahu::Mount::resolve(id));
    Oahu::Mount late;
    late.setMountId(id);
    CHECK(!late.model());
    CHECK(QTest::qWaitFor([&] { return editor.isNull() && !retained.model() && !placement->model(); }));
    CHECK(detached.size() == 1);
    CHECK(click(window, "open"));
    CHECK(QTest::qWaitFor([&] { return find(window->contentItem(), "title") != nullptr; }));
    CHECK(placement->model() && placement->mountId() != id && !Oahu::Mount::resolve(id));
    CHECK(find(window->contentItem(), "title")->property("text") == "PLAN");
    if (auto path = qEnvironmentVariable("OAHU_QT_CAPTURE"); !path.isEmpty()) {
        QTest::qWait(150);
        CHECK(window->grabWindow().save(path));
    }
    // Keep Qt running until the parent's scope alone closes the second child.
    QGuiApplication::setQuitOnLastWindowClosed(false);
    const auto secondId = placement->mountId();
    QPointer<QObject> second = placement->model();
    CHECK(window->close());
    CHECK(QTest::qWaitFor([&] { return !second && !Oahu::Mount::resolve(secondId); }));
    std::puts("PASS mounted child, stale ID, retained placement and parent-driven teardown");
    return true;
}
}

extern "C" void editing_check()
{
    QTimer::singleShot(0, qApp, [] { QCoreApplication::exit(exercise() ? 0 : 1); });
}
