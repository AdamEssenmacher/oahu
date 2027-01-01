#include "GalleryViewModel.h"
#include <QGuiApplication>
#include <QQuickItem>
#include <QQuickWindow>
#include <QTest>
#include <QTimer>
#include <cstdio>

namespace {
using OahuGenerated::GalleryViewModel;

#define CHECK(test) do { if (!(test)) { \
    std::fprintf(stderr, "Planner check failed at line %d: %s\n", __LINE__, #test); return false; \
} } while (false)

QQuickItem *find(QQuickItem *item, const QString &name)
{
    if (!item->isVisible())
        return nullptr;
    if (item->objectName() == name)
        return item;
    for (auto *child : item->childItems())
        if (auto *found = find(child, name))
            return found;
    return nullptr;
}

bool exercise(const QString &stage)
{
    QQuickWindow *window = nullptr;
    for (auto *candidate : QGuiApplication::topLevelWindows())
        if (candidate->isVisible() && qobject_cast<QQuickWindow *>(candidate))
            window = qobject_cast<QQuickWindow *>(candidate);
    CHECK(window && QTest::qWaitForWindowExposed(window));
    auto *gallery = window->property("gallery").value<GalleryViewModel *>();
    CHECK(gallery);
    const auto item = [window](const QString &name) { return find(window->contentItem(), name); };
    const auto text = [&](const QString &name) {
        const auto *control = item(name);
        return control ? control->property("text").toString() : QString();
    };
    const auto click = [&](const QString &name) {
        auto *button = item(name);
        if (!button || !button->isEnabled())
            return false;
        QTest::mouseClick(window, Qt::LeftButton, Qt::NoModifier,
                          button->mapToScene(button->boundingRect().center()).toPoint());
        return true;
    };
    const auto capture = [&](const QString &name) {
        auto path = qEnvironmentVariable("OAHU_QT_CAPTURE");
        if (path.isEmpty())
            return true;
        QTest::mouseMove(window, QPoint(2, 2));
        QTest::qWait(190);
        return window->grabWindow().save(path + "/" + name + ".png");
    };
    const auto saved = [&] {
        return gallery->storage() == "Saved" && text("storage") == "Changes saved";
    };

    CHECK(QTest::qWaitFor([&] { return gallery->storage() != "Loading"; }));
    if (stage == "recover") {
        CHECK(gallery->storage() == "InvalidPlanner");
        CHECK(click("recover"));
        CHECK(QTest::qWaitFor([&] { return item("confirmRecovery") != nullptr; }));
        CHECK(click("confirmRecovery"));
        CHECK(QTest::qWaitFor([&] { return gallery->storage() == "Ready"; }));
    }
    CHECK(gallery->storage() == "Ready" && gallery->selection() == "Studio");
    CHECK(QTest::qWaitFor([&] { return item("title-studio-proof") != nullptr; }));
    auto *agenda = gallery->studioAgenda();
    const auto keyAt = [agenda](int i) { return agenda->index(i, 0).data(Oahu::KeyedList::Key).toString(); };
    const auto checkAgenda = [&](bool done) {
        const int proof = done ? 2 : 1;
        const int references = done ? 1 : 2;
        auto *box = item("toggle-studio-proof");
        auto *first = item("row-studio-illustrations");
        auto *second = item("row-" + keyAt(1));
        auto *third = item("row-" + keyAt(2));
        return agenda->rowCount() == 3 && keyAt(0) == "studio-illustrations" &&
               keyAt(proof) == "studio-proof" && keyAt(references) == "studio-references" &&
               first && second && third && first->y() < second->y() && second->y() < third->y() &&
               box && box->property("checked").toBool() == done && text("title-studio-proof") == "Check the proof" &&
               gallery->openMinutes() == (done ? 120 : 180) &&
               text("remaining") == (done ? "120 min remaining" : "180 min remaining") &&
               item("warning-studio-illustrations") && item("warning-studio-references") &&
               bool(item("warning-studio-proof")) == !done;
    };

    if (stage == "complete") {
        CHECK(QTest::qWaitFor([&] { return checkAgenda(false); }));
        CHECK(capture("Agenda"));
        const QPersistentModelIndex original(agenda->index(1, 0));
        CHECK(click("toggle-studio-proof"));
        CHECK(QTest::qWaitFor([&] { return checkAgenda(true) && saved(); }));
        CHECK(original.isValid() && original.row() == 2 && original.data(Oahu::KeyedList::Key) == "studio-proof");
        CHECK(capture("Completed"));
        std::puts("PASS Check the proof moved from second to last, 180 to 120 min, two conflicts, Changes saved");
    } else if (stage == "reopen") {
        CHECK(QTest::qWaitFor([&] { return checkAgenda(true); }));
        CHECK(click("title-studio-proof"));
        CHECK(QTest::qWaitFor([&] { return text("completeTask") == "Reopen task"; }));
        CHECK(text("detailTitle") == "Check the proof" && text("draft") == "Check the proof");
        CHECK(capture("Editor"));
        CHECK(click("completeTask"));
        CHECK(QTest::qWaitFor([&] { return text("completeTask") == "Complete task" && saved(); }));
        CHECK(click("back"));
        CHECK(QTest::qWaitFor([&] { return checkAgenda(false); }));
        std::puts("PASS restart at 120 min, mounted task editor reopened the task, Agenda restored to 180 min");
    } else if (stage == "verify") {
        CHECK(QTest::qWaitFor([&] { return checkAgenda(false); }));
        std::puts("PASS second restart retained the reopened task and 180 min");
    } else if (stage == "recover") {
        CHECK(QTest::qWaitFor([&] { return checkAgenda(false); }));
        std::puts("PASS confirmed recovery of an unreadable planner restored the example tasks");
    } else if (stage == "edit") {
        CHECK(click("nav-1"));
        CHECK(QTest::qWaitFor([&] { return item("star-studio-proof") != nullptr; }));
        CHECK(click("star-studio-proof"));
        CHECK(click("nav-2"));
        CHECK(QTest::qWaitFor([&] { return item("title-studio-proof") && !item("title-studio-references"); }));
        CHECK(click("title-studio-proof"));
        CHECK(QTest::qWaitFor([&] { return text("draft") == "Check the proof"; }));
        item("draft")->forceActiveFocus();
        QTest::keyClick(window, Qt::Key_End);
        QTest::keyClick(window, 's');
        CHECK(QTest::qWaitFor([&] { return item("saveTask") && item("saveTask")->isEnabled(); }));
        CHECK(click("saveTask"));
        CHECK(QTest::qWaitFor([&] { return text("title-studio-proof") == "Check the proofs" && saved(); }));
        CHECK(click("title-studio-proof"));
        CHECK(QTest::qWaitFor([&] { return item("deleteTask") != nullptr; }));
        CHECK(click("deleteTask"));
        CHECK(QTest::qWaitFor([&] { return item("confirmDelete") != nullptr; }));
        CHECK(click("confirmDelete"));
        CHECK(QTest::qWaitFor([&] { return item("undo") && !item("title-studio-proof"); }));
        CHECK(click("undo"));
        CHECK(QTest::qWaitFor([&] { return text("title-studio-proof") == "Check the proofs" && saved(); }));
        CHECK(click("star-studio-proof"));
        CHECK(QTest::qWaitFor([&] { return !item("title-studio-proof") && saved(); }));
        CHECK(click("nav-3"));
        CHECK(click("refresh"));
        CHECK(QTest::qWaitFor([&] { return item("acceptSuggestion") && item("acceptSuggestion")->isEnabled(); }));
        CHECK(click("acceptSuggestion"));
        CHECK(click("nav-0"));
        CHECK(QTest::qWaitFor([&] { return text("remaining") == "240 min remaining" && saved(); }));
        CHECK(click("newTask"));
        CHECK(QTest::qWaitFor([&] { return item("newTitle") && item("newTitle")->hasActiveFocus(); }));
        QTest::keyClick(window, 'a');
        QTest::keyClick(window, Qt::Key_Return);
        CHECK(QTest::qWaitFor([&] { return text("remaining") == "300 min remaining" && saved(); }));
        CHECK(item("workspace"));
        item("workspace")->forceActiveFocus();
        QTest::keyClick(window, Qt::Key_Down);
        CHECK(QTest::qWaitFor([&] { return item("title-home-seedlings") && text("remaining") == "120 min remaining"; }));
        std::puts("PASS Favorites, edit, delete and undo, Inbox suggestion, new task and workspace switch");
    } else {
        return false;
    }
    CHECK(window->close());
    return true;
}
}

extern "C" void planner_check(const char *stage)
{
    QTimer::singleShot(0, qApp, [step = QString::fromUtf8(stage)] {
        QCoreApplication::exit(exercise(step) ? 0 : 1);
    });
}
