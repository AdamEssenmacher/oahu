#include "WorkspaceViewModel.h"
#include "EditorViewModel.h"
#include <mount.h>
#include <cstring>

using namespace OahuGenerated;

static bool show(WorkspaceViewModel *model)
{
    return model->openWindow(model->moduleUri, "Workspace", {{"workspace", QVariant::fromValue(model)}});
}

extern "C" const OahuProvider *oahu_qt_provider(const char *contract)
{
    if (std::strcmp(contract, WorkspaceViewModel::contractName) == 0)
        return Oahu::provider<WorkspaceViewModel, show>();
    if (std::strcmp(contract, EditorViewModel::contractName) == 0)
        return Oahu::provider<EditorViewModel>();
    return nullptr;
}

extern "C" int editing_resolves(int64_t id)
{
    return Oahu::Mount::resolve(QString::number(id)) != nullptr;
}
