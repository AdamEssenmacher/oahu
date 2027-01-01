#include "CounterViewModel.h"
#include <cstring>

using OahuGenerated::CounterViewModel;

static bool show(CounterViewModel *model)
{
    return model->openWindow(CounterViewModel::moduleUri, "Main", {{"counter", QVariant::fromValue(model)}});
}

extern "C" const OahuProvider *oahu_qt_provider(const char *contract)
{
    if (std::strcmp(contract, CounterViewModel::contractName) != 0)
        return nullptr;
    return Oahu::provider<CounterViewModel, show>();
}
