namespace AdamE.Oahu.Apple;

/// <summary>
/// The actions a host has queued for its thread, oldest first, with one native post for each. Platform-free, so the
/// .NET tests compile it too.
/// </summary>
/// <remarks>
/// The host posts one native callback for each action, and each callback takes the oldest action. So a post allocates
/// nothing but when the ring grows, and the actions run in the order they were queued. The lock is held across the
/// native post, so a callback cannot take the action before the post is decided: a refused or throwing post takes
/// this action back off the tail, and it never runs, while each accepted post leaves exactly one action for exactly
/// one callback.
/// </remarks>
/// <param name="post">Posts one native callback that will call <see cref="Take"/>; false if it was refused.</param>
internal sealed class ActionRing(Func<bool> post)
{
    // The queued actions, oldest at _head. Under _lock.
    private readonly Lock _lock = new();
    private Action?[] _actions = new Action?[16];
    private int _head;
    private int _count;

    /// <summary>How many actions wait. For tests.</summary>
    internal int Count
    {
        get
        {
            lock (_lock)
                return _count;
        }
    }

    /// <summary>Queues the action and posts a callback for it; takes the action back if the post fails.</summary>
    internal bool Post(Action action)
    {
        lock (_lock)
        {
            if (_count == _actions.Length)
                Grow();
            _actions[(_head + _count) % _actions.Length] = action;
            _count++;

            var accepted = false;
            try
            {
                accepted = post();
            }
            finally
            {
                // Still the tail: no callback can take an action while the lock is held.
                if (!accepted)
                    _actions[(_head + --_count) % _actions.Length] = null;
            }

            return accepted;
        }
    }

    /// <summary>Takes the oldest action, or null if none waits.</summary>
    internal Action? Take()
    {
        lock (_lock)
        {
            if (_count == 0)
                return null;
            var action = _actions[_head];
            _actions[_head] = null;
            _head = (_head + 1) % _actions.Length;
            _count--;
            return action;
        }
    }

    private void Grow()
    {
        var larger = new Action?[_actions.Length * 2];
        for (var index = 0; index < _count; index++)
            larger[index] = _actions[(_head + index) % _actions.Length];
        _actions = larger;
        _head = 0;
    }
}
