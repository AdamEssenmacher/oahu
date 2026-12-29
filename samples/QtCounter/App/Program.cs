using AdamE.Oahu;
using Shared;

return OahuScreens.Run(() => OahuScreens.Open<ICounterViewModel>(new Counter()));
