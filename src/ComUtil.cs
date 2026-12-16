// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace NetTrain
{
    static class ComUtil
    {
        // Enumerates a late-bound COM collection. Tries the normal IEnumerable route first, then
        // asks IDispatch for _NewEnum (DISPID -4) directly, which .NET hands back as an IEnumerator.
        public static IEnumerable<object> Enumerate(object collection)
        {
            var list = new List<object>();
            var e = collection as IEnumerable;
            if (e != null)
            {
                foreach (object o in e) list.Add(o);
                return list;
            }
            var en = (IEnumerator)collection.GetType().InvokeMember("[DISPID=-4]",
                BindingFlags.InvokeMethod | BindingFlags.GetProperty, null, collection, null);
            while (en.MoveNext()) list.Add(en.Current);
            return list;
        }
    }
}
