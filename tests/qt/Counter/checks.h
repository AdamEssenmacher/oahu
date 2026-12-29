#pragma once
#include <cstdio>
#include <QApplication>
#include <QPointer>
#include <QQuickItem>
#include <QQuickStyle>
#include <QQuickWindow>
#include <QTest>
#include <QTimer>

inline void useDesktopStyle()
{
    if (qEnvironmentVariableIsEmpty("QT_QUICK_CONTROLS_STYLE"))
        QQuickStyle::setStyle("org.kde.desktop");
}

inline QQuickItem *item(QQuickItem *root, const QString &name)
{
    if (root->objectName() == name)
        return root;
    for (auto *child : root->childItems())
        if (auto *match = item(child, name))
            return match;
    return nullptr;
}

inline bool shows(QQuickWindow *window, int value)
{
    const auto *label = item(window->contentItem(), "count");
    return label && label->isVisible() && label->property("text").toString() == QString::number(value);
}

inline bool click(QQuickWindow *window, const QString &name)
{
    auto *button = item(window->contentItem(), name);
    if (!button || !button->isVisible() || !button->isEnabled())
        return false;
    QTest::mouseClick(window, Qt::LeftButton, Qt::NoModifier,
                      button->mapToScene(button->boundingRect().center()).toPoint());
    return true;
}

inline bool exercise(int count)
{
    QList<QQuickWindow *> windows;
    for (auto *window : QGuiApplication::topLevelWindows())
        if (auto *quick = qobject_cast<QQuickWindow *>(window); quick && quick->isVisible())
            windows.append(quick);
    if (windows.size() != count)
        return false;
    for (auto *window : windows)
        if (!QTest::qWaitForWindowExposed(window) || !QTest::qWaitFor([window] { return shows(window, 41); }))
            return false;
    auto *first = windows.first();
    auto *last = windows.last();
    if (count == 2) {
        QPointer<QQuickWindow> hidden = first;
        first->hide();
        QTest::qWait(50);
        if (!hidden)
            return false;
        first->show();
        if (!QTest::qWaitForWindowExposed(first))
            return false;
    }
    if (!click(first, "increment") || !shows(first, 42) || !shows(last, 42) ||
        !click(last, "reset") || !shows(first, 41) || !shows(last, 41))
        return false;
    if (count == 2) {
        QPointer<QQuickWindow> closed = first;
        if (!first->close() || !QTest::qWaitFor([&closed] { return closed.isNull(); }))
            return false;
    }
    if (!click(last, "increment") || !shows(last, 42))
        return false;
    const auto screenshot = qEnvironmentVariable("OAHU_QT_CAPTURE");
    if (count == 2 && !screenshot.isEmpty()) {
        QTest::qWait(250);
        if (!last->grabWindow().save(screenshot))
            return false;
    }
    return true;
}

inline void checkCounters(int count)
{
    QTimer::singleShot(0, qApp, [count] {
        const bool passed = exercise(count);
        std::fprintf(stderr, "%s Kirigami (%d window%s, %s)\n", passed ? "PASS" : "FAIL",
                     count, count == 1 ? "" : "s", qPrintable(QGuiApplication::platformName()));
        QCoreApplication::exit(passed ? 0 : 1);
    });
}
