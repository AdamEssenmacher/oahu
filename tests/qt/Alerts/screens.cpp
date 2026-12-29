#include "ControlsViewModel.h"
#include <cstring>

using OahuGenerated::ControlsViewModel;

bool showAlerts(ControlsViewModel *model)
{
    return model->openWindow(model->moduleUri, "Alerts", {{"alerts", QVariant::fromValue(model)}});
}

extern "C" const OahuProvider *oahu_qt_provider(const char *contract)
{
    return std::strcmp(contract, ControlsViewModel::contractName) == 0
        ? Oahu::provider<ControlsViewModel, showAlerts>() : nullptr;
}
