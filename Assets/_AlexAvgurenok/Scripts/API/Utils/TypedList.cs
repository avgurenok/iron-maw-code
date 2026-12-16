using System;
using System.Collections;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public interface ITypedList : IList
    {
        Type ItemType { get; }
    }

    public interface ITypedList<T> : ITypedList, IList<T> { }

    public class TypedList<T> : List<T>, ITypedList
    {
        public Type ItemType => typeof(T);
    }
}