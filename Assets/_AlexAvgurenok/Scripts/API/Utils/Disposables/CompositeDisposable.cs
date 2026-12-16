using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class CompositeDisposable : IDisposable
{
    public int Count => _items.Count;
    private readonly List<IDisposable> _items = new();
    private bool _disposed;

    public void Add(params IDisposable[] disposables)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(CompositeDisposable));

        foreach (var d in disposables)
            _items.Add(d);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        foreach (var d in _items)
        {
            try
            {
                d.Dispose();
            }
            catch (Exception e)
            {
                // A throwing Dispose is a bug in the owner; keep the stack, never stop the remaining disposals.
                Debug.LogException(e);
            }
        }

        _items.Clear();
    }
}