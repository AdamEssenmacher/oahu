using AdamE.Oahu.Hosting;

namespace AdamE.Oahu;

// An editable of Oahu's own, which binds to a loop as it is edited: the exporter binds it before an edit, and faults
// an edit from a screen of another loop before the edit runs.
internal interface IOahuBuiltInEditable
{
    // Binds the editable to the calling thread's loop, unless it is bound, and returns the loop it is bound to.
    // Throws an InvalidOperationException on a thread with no loop while it is unbound.
    OahuLoop BindForEdit();

    // What it is, for a fault's message: "an editable source", or "an editable made with OahuEditable.FromProperty".
    string Kind { get; }
}
