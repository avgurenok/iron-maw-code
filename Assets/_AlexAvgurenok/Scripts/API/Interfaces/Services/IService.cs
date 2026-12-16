using System;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public interface IService
    {
        IEnumerable<(Type ServiceInterfaceType, object Implementation)> GetAllServices()
        {
            return ReflectionHelper.GetInterfaceViews(this, typeof(IService));
        }
    }
}