// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Guard;

// T059 RED: every test class that builds WPF windows/views (UiSession or an App DependencyObject type) must be in the
// serial "Views" collection, otherwise parallel LoadComponent calls race (PackagePart.IsStreamClosed NRE).
// Reflection only (fields, params, return types, locals of the class and its nested closure types); headless.
public sealed class ViewsCollectionGuardTests
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    [Fact]
    public void ViewsCollection_EveryTestClassUsingUiSessionOrAppViews_IsInViewsCollection()
    {
        Assembly testAsm = typeof(UiSession).Assembly;
        Assembly appAsm = typeof(OpenTurzx.App.Views.EditorWindow).Assembly;

        List<Type> testClasses = testAsm.GetTypes()
            .Where(t => t.IsClass && !t.IsNested && !t.IsAbstract && !t.IsGenericTypeDefinition && HasTestMethod(t))
            .ToList();

        var offenders = new List<string>();
        int uiClasses = 0, compliantUi = 0;
        foreach (Type cls in testClasses)
        {
            bool inViews = CollectionName(cls) == "Views";
            bool usesUi = ScopeTypes(cls).Any(t => IsUiType(t, appAsm));
            if (!usesUi) continue;
            uiClasses++;
            if (inViews) compliantUi++;
            else offenders.Add(cls.FullName!);
        }

        Assert.True(testClasses.Count > 100, "scanned only " + testClasses.Count + " test classes");
        Assert.True(compliantUi > 20, "only " + compliantUi + " UI classes already in Views (guard is vacuous)");
        Assert.True(offenders.Count == 0,
            "Test classes using UiSession/App views outside [Collection(\"Views\")] (" + offenders.Count + " of " + uiClasses + "): "
            + string.Join(", ", offenders.OrderBy(n => n, StringComparer.Ordinal)));
    }

    private static string? CollectionName(Type t) =>
        t.GetCustomAttributesData().Where(a => a.AttributeType == typeof(CollectionAttribute))
            .Select(a => a.ConstructorArguments.Count > 0 ? a.ConstructorArguments[0].Value as string : null).FirstOrDefault();

    private static bool HasTestMethod(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Any(m => m.GetCustomAttributes(typeof(FactAttribute), true).Length > 0);

    private static bool IsUiType(Type t, Assembly appAsm) =>
        t == typeof(UiSession) || (typeof(DependencyObject).IsAssignableFrom(t) && t.Assembly == appAsm);

    private static IEnumerable<Type> ScopeTypes(Type cls)
    {
        var queue = new Queue<Type>();
        queue.Enqueue(cls);
        while (queue.Count > 0)
        {
            Type scope = queue.Dequeue();
            foreach (Type n in scope.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) queue.Enqueue(n);

            var raw = new List<Type>();
            raw.AddRange(scope.GetFields(Declared).Select(f => f.FieldType));
            foreach (MethodBase m in scope.GetMethods(Declared).Cast<MethodBase>().Concat(scope.GetConstructors(Declared)))
            {
                raw.AddRange(m.GetParameters().Select(p => p.ParameterType));
                if (m is MethodInfo mi) raw.Add(mi.ReturnType);
                MethodBody? body = m.GetMethodBody();
                if (body != null) raw.AddRange(body.LocalVariables.Select(l => l.LocalType));
            }
            foreach (Type r in raw)
                foreach (Type u in Unwrap(r)) yield return u;
        }
    }

    private static IEnumerable<Type> Unwrap(Type t)
    {
        if (t.HasElementType) { foreach (Type e in Unwrap(t.GetElementType()!)) yield return e; yield break; }
        yield return t;
        if (t.IsGenericType)
            foreach (Type a in t.GetGenericArguments())
                foreach (Type e in Unwrap(a)) yield return e;
    }
}
