#include "CounterViewModel.h"
#include "checks.h"
#include <cstring>

using OahuGenerated::CounterViewModel;

namespace {
bool stale = false;
bool failNext = false;

bool show(CounterViewModel *model)
{
    if (failNext) {
        failNext = false;
        model->increment(); // Pending delivery to a model the host must discard.
        return false;
    }
    return model->openWindow(CounterViewModel::moduleUri, "Main", {{"model", QVariant::fromValue(model)}});
}
}

extern "C" const OahuProvider *oahu_qt_provider(const char *contract)
{
    if (std::strcmp(contract, CounterViewModel::contractName) != 0)
        return nullptr;
    const auto *provider = Oahu::provider<CounterViewModel, show>();
    if (stale) {
        static OahuProvider mismatch = *provider;
        mismatch.hash = provider->hash ^ 1;
        mismatch.create = []() -> void * { qFatal("Stale provider created a model."); };
        return &mismatch;
    }
    [[maybe_unused]] static const bool styled = [] { useDesktopStyle(); return true; }();
    return provider;
}

extern "C" void counter_check() { checkCounters(2); }
extern "C" void counter_stale() { stale = true; }
extern "C" void counter_fail_next() { failNext = true; }
