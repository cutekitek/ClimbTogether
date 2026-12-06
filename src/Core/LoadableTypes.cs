using System;
using System.Reflection;

namespace ClimbTogether
{
    public static class LoadableTypes
    {
        public static Type[] Of(Assembly asm)
        {
            try { return asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return Array.FindAll(e.Types, t => t != null); }
        }
    }
}
