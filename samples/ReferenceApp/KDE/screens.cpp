#include "GalleryViewModel.h"
#include "TaskDetailViewModel.h"
#include "InboxViewModel.h"
#include "DigestViewModel.h"
#include "CounterViewModel.h"
#include "EditingViewModel.h"
#include "ControlsViewModel.h"
#include "LoadsViewModel.h"
#include "PasswordFormViewModel.h"
#include <QQuickStyle>
#include <cstring>

using namespace OahuGenerated;

static bool show(GalleryViewModel *model)
{
    if (qEnvironmentVariableIsEmpty("QT_QUICK_CONTROLS_STYLE"))
        QQuickStyle::setStyle("org.kde.desktop");
    return model->openWindow(model->moduleUri, "Planner", {{"gallery", QVariant::fromValue(model)}});
}

// Gallery mounts the task details, both inboxes and the Explore examples
// during construction and load. Only the gallery opens a top-level window.
extern "C" const OahuProvider *oahu_qt_provider(const char *contract)
{
    if (std::strcmp(contract, GalleryViewModel::contractName) == 0)
        return Oahu::provider<GalleryViewModel, show>();
    static const QHash<QByteArray, const OahuProvider *> children{
        {TaskDetailViewModel::contractName, Oahu::provider<TaskDetailViewModel>()},
        {InboxViewModel::contractName, Oahu::provider<InboxViewModel>()},
        {DigestViewModel::contractName, Oahu::provider<DigestViewModel>()},
        {CounterViewModel::contractName, Oahu::provider<CounterViewModel>()},
        {EditingViewModel::contractName, Oahu::provider<EditingViewModel>()},
        {ControlsViewModel::contractName, Oahu::provider<ControlsViewModel>()},
        {LoadsViewModel::contractName, Oahu::provider<LoadsViewModel>()},
        {PasswordFormViewModel::contractName, Oahu::provider<PasswordFormViewModel>()}
    };
    return children.value(contract);
}
