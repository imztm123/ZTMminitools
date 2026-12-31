using Mono.Cecil;

namespace Ddh.Build;

// Keep the original type definitions and bodies. If DDH or an imported
// component calls into a reviewed family, retain the concrete dependency too.
// Convention-only references (registry discovery etc.) belong in the policy.
internal sealed class Dependencies
{
    private readonly HashSet<TypeDefinition> _unused;
    private readonly Queue<TypeDefinition> _todo=new();
    private readonly Dictionary<string,TypeDefinition> _byName;

    private Dependencies(ModuleDefinition module,HashSet<TypeDefinition> candidates)
    {
        _unused=candidates;
        _byName=module.Types.ToDictionary(t=>t.FullName,StringComparer.Ordinal);
        foreach(var type in module.Types)
            if (!_unused.Contains(type)) _todo.Enqueue(type);
    }

    internal static int Trim(ModuleDefinition module,HashSet<TypeDefinition> candidates)
    {
        var graph=new Dependencies(module,candidates);
        while(graph._todo.TryDequeue(out var type)) graph.Walk(type);
        // Cecil's collection owns module links. Rebuild it once rather
        // than shifting thousands of rows for individual removals.
        var kept=module.Types.Where(t=>!candidates.Contains(t)).ToArray();
        module.Types.Clear();
        foreach(var type in kept) module.Types.Add(type);
        return candidates.Count;
    }

    private void Keep(TypeDefinition type)
    {
        while (type.DeclaringType!=null) type=type.DeclaringType;
        if (_unused.Remove(type)) _todo.Enqueue(type);
    }

    private void Visit(TypeReference? type)
    {
        if (type==null || type is GenericParameter) return;
        switch(type)
        {
            case TypeDefinition definition: Keep(definition); return;
            case GenericInstanceType generic:
                foreach(var arg in generic.GenericArguments) Visit(arg);
                break;
            case FunctionPointerType fn:
                Visit(fn.ReturnType);
                foreach (var p in fn.Parameters) Visit(p.ParameterType);
                return;
            case IModifierType modifier: Visit(modifier.ModifierType); break;
        }
        if (type is TypeSpecification spec) Visit(spec.ElementType);
        else if (type.DeclaringType!=null) Visit(type.DeclaringType);
        else if (_byName.TryGetValue(type.FullName,out var root)) Keep(root);
    }

    private void VisitMethod(MethodReference? method)
    {
        if (method==null) return;
        Visit(method.DeclaringType);
        Visit(method.ReturnType);
        foreach (var p in method.Parameters) Visit(p.ParameterType);
        if (method is GenericInstanceMethod generic)
            foreach (var arg in generic.GenericArguments) Visit(arg);
    }

    private void AttributeValue(CustomAttributeArgument arg)
    {
        Visit(arg.Type);
        if (arg.Value is TypeReference type) Visit(type);
        if (arg.Value is CustomAttributeArgument inner) AttributeValue(inner);
        if (arg.Value is CustomAttributeArgument[] array) foreach(var value in array) AttributeValue(value);
    }

    private void Attributes(ICustomAttributeProvider owner)
    {
        if (!owner.HasCustomAttributes) return;
        foreach(var attribute in owner.CustomAttributes)
        {
            VisitMethod(attribute.Constructor);
            if (attribute.AttributeType.Namespace.StartsWith("System",StringComparison.Ordinal)) continue;
            foreach (var arg in attribute.ConstructorArguments) AttributeValue(arg);
            foreach (var arg in attribute.Properties) AttributeValue(arg.Argument);
            foreach (var arg in attribute.Fields) AttributeValue(arg.Argument);
        }
    }

    private void Generics(IGenericParameterProvider owner)
    {
        if(!owner.HasGenericParameters) return;
        foreach(var p in owner.GenericParameters)
        {
            Attributes(p);
            foreach(var c in p.Constraints) { Visit(c.ConstraintType); Attributes(c); }
        }
    }

    private void Walk(TypeDefinition type)
    {
        Visit(type.BaseType);
        Attributes(type);
        Generics(type);
        foreach(var n in type.NestedTypes) Walk(n);
        foreach(var it in type.Interfaces) { Visit(it.InterfaceType); Attributes(it); }
        foreach(var f in type.Fields) { Visit(f.FieldType); Attributes(f); }
        foreach(var p in type.Properties) { Visit(p.PropertyType); Attributes(p); }
        foreach(var e in type.Events) { Visit(e.EventType); Attributes(e); }
        foreach(var m in type.Methods)
        {
            Visit(m.ReturnType);
            Attributes(m);
            Attributes(m.MethodReturnType);
            Generics(m);
            foreach(var p in m.Parameters) { Visit(p.ParameterType); Attributes(p); }
            foreach(var mr in m.Overrides) VisitMethod(mr);
            if(!m.HasBody) continue;
            foreach(var local in m.Body.Variables) Visit(local.VariableType);
            foreach(var handler in m.Body.ExceptionHandlers) Visit(handler.CatchType);
            foreach(var ins in m.Body.Instructions)
            {
                switch(ins.Operand)
                {
                    case TypeReference t: Visit(t); break;
                    case FieldReference f: Visit(f.DeclaringType); Visit(f.FieldType); break;
                    case MethodReference mr: VisitMethod(mr); break;
                    case CallSite call:
                        Visit(call.ReturnType);
                        foreach(var p in call.Parameters) Visit(p.ParameterType);
                        break;
                    case string name when name.StartsWith("BossMod.",StringComparison.Ordinal):
                        if (_byName.TryGetValue(name,out var resolved)) Keep(resolved);
                        break;
                }
            }
        }
    }
}
