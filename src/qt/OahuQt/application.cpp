#include <QApplication>
#include <QMetaObject>
#include <memory>
#include <vector>
#include <unistd.h>

namespace {
// Qt can reorder argv and keeps its storage until the application is destroyed.
int argc;
std::vector<QByteArray> arguments;
std::vector<char *> argv;
std::unique_ptr<QApplication> app;
std::unique_ptr<QObject> receiver;
void (*dispatch)(void *);
void *context;
}

extern "C" int oahu_qt_initialize(int count, const char *const *args, void (*callback)(void *), void *state)
{
    if (gettid() != getpid() || !argv.empty() || QCoreApplication::instance() || count < 1)
        return 0;
    argc = count;
    for (int i = 0; i < count; ++i)
        arguments.emplace_back(args[i]);
    for (auto &arg : arguments)
        argv.push_back(arg.data());
    argv.push_back(nullptr);
    app = std::make_unique<QApplication>(argc, argv.data());
    receiver = std::make_unique<QObject>();
    dispatch = callback;
    context = state;
    return 1;
}

// Called under the managed dispatcher's lock, even for posts from workers.
extern "C" int oahu_qt_post()
{
    return QMetaObject::invokeMethod(receiver.get(), [] { dispatch(context); }, Qt::QueuedConnection);
}

extern "C" int oahu_qt_exec() { return QCoreApplication::exec(); }

extern "C" void oahu_qt_exit(int code)
{
    QMetaObject::invokeMethod(receiver.get(), [code] { QCoreApplication::exit(code); }, Qt::QueuedConnection);
}

extern "C" void oahu_qt_shutdown()
{
    receiver.reset(); // Discard pending wakeups before the dispatcher handle is freed.
    app.reset();
}
