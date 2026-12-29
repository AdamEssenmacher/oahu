#include "SessionViewModel.h"
#include <cstring>

using OahuGenerated::SessionViewModel;

static bool show(SessionViewModel *model)
{
    return model->openWindow(model->moduleUri, "Probe", {{"session", QVariant::fromValue(model)}});
}

extern "C" const OahuProvider *oahu_qt_provider(const char *contract)
{
    return std::strcmp(contract, SessionViewModel::contractName) == 0
        ? Oahu::provider<SessionViewModel, show>() : nullptr;
}
