using AdamE.Oahu;
using FirstReact;

// The page started the host before it ran this. The mount opens the page's generated model of the contract, and
// ShowRoot names it as the screen the page draws first. Main then returns, and the runtime stays for the page's calls.
var counter = OahuScreens.Mount<ICounterViewModel>(new Counter());
OahuScreens.ShowRoot(counter);
