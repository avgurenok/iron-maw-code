using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Avgurenok.API
{
    public static class ReflectionHelper
    {
        /// <summary>
        /// Returns interfaces implemented by <paramref name="type"/> that directly or indirectly inherit
        /// <paramref name="baseInterface"/>. Supports open generic definitions (e.g. typeof(IBase&lt;&gt;)).
        /// </summary>
        public static IEnumerable<Type> GetInterfacesInheriting(Type type, Type baseInterface)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (baseInterface == null) throw new ArgumentNullException(nameof(baseInterface));
            if (!baseInterface.IsInterface && !(baseInterface.IsGenericTypeDefinition && baseInterface.IsInterface))
                throw new ArgumentException("baseInterface must be an interface or an open generic interface.", nameof(baseInterface));

            var implemented = type.GetInterfaces(); // Includes inherited interfaces.
            bool baseIsOpenGeneric = baseInterface.IsGenericTypeDefinition;

            bool InheritsBase(Type candidate)
            {
                if (baseIsOpenGeneric)
                {
                    if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == baseInterface)
                        return true;

                    // Or one of candidate's own interfaces is that generic.
                    return candidate.GetInterfaces()
                                    .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == baseInterface);
                }
                else
                {
                    return baseInterface.IsAssignableFrom(candidate);
                }
            }

            // Exclude baseInterface itself; callers want derived interfaces.
            return implemented.Where(i => i != baseInterface && InheritsBase(i));
        }

        /// <summary>
        /// Returns (interface, object) pairs for each implemented interface that inherits baseInterface
        /// (open generics supported).
        /// </summary>
        public static IEnumerable<(Type InterfaceType, object Implementation)> GetInterfaceViews(object implementation, Type baseInterface)
        {
            if (implementation == null) throw new ArgumentNullException(nameof(implementation));
            if (baseInterface == null) throw new ArgumentNullException(nameof(baseInterface));
            if (!baseInterface.IsInterface && !(baseInterface.IsGenericTypeDefinition && baseInterface.IsInterface))
                throw new ArgumentException("baseInterface must be an interface or an open generic interface.", nameof(baseInterface));

            var impl = implementation.GetType();
            var implementedInterfaces = impl.GetInterfaces();

            bool baseIsOpenGeneric = baseInterface.IsGenericTypeDefinition;

            bool InterfaceInheritsBase(Type candidate)
            {
                if (baseIsOpenGeneric)
                {
                    // Matches IConcrete : IBase<string> as well as IConcrete : IOther where IOther : IBase<...>.
                    if (candidate.IsGenericType && candidate.GetGenericTypeDefinition() == baseInterface)
                        return true;

                    return candidate.GetInterfaces()
                                    .Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == baseInterface);
                }
                else
                {
                    return baseInterface.IsAssignableFrom(candidate);
                }
            }

            foreach (var iface in implementedInterfaces)
            {
                if (iface == baseInterface)
                    continue;

                if (!InterfaceInheritsBase(iface))
                    continue;

                if (iface.IsInstanceOfType(implementation))
                    yield return (iface, implementation);
            }
        }

        /// <summary>
        /// Invokes namedMethod on every interface view found by <see cref="GetInterfaceViews"/>.
        /// </summary>
        public static void InvokeOnInterfaceViews(object implementation, Type baseInterface, string namedMethod, params object[] args)
        {
            foreach (var (iface, inst) in GetInterfaceViews(implementation, baseInterface))
            {
                var method = iface.GetMethod(namedMethod, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (method == null) continue;
                method.Invoke(inst, args);
            }
        }

        /// <summary>
        /// Checks whether the object implements IInterface&lt;T&gt; for any T.
        /// </summary>
        public static bool ImplementsGenericInterface(
            object instance,
            Type genericInterfaceDefinition)
        {
            if (instance == null)
                return false;

            if (genericInterfaceDefinition == null)
                throw new ArgumentNullException(nameof(genericInterfaceDefinition));

            if (!genericInterfaceDefinition.IsInterface ||
                !genericInterfaceDefinition.IsGenericTypeDefinition)
            {
                throw new ArgumentException(
                    "Type must be a generic interface definition, e.g. typeof(IMyInterface<>)");
            }

            return instance
                .GetType()
                .GetInterfaces()
                .Any(i =>
                    i.IsGenericType &&
                    i.GetGenericTypeDefinition() == genericInterfaceDefinition);
        }
    }
}