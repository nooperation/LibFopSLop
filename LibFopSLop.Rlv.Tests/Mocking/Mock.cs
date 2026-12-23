using System.Linq.Expressions;
using System.Reflection;

namespace LibFopSLop.Rlv.Tests.Mocking
{
    /// <summary>
    /// A small recording stand-in for an interface, with the subset of the usual mocking calls these tests
    /// use (Setup/Returns/ReturnsAsync/Callback, Verify with Times, VerifyNoOtherCalls, It.IsAny, It.Is).
    /// It exists so the suite needs no mocking package.
    /// </summary>
    public sealed class Mock<T> where T : class
    {
        private readonly object _gate = new();
        private readonly List<MockInvocation> _invocations = [];
        private readonly List<MockSetup> _setups = [];

        public Mock()
        {
            Object = DispatchProxy.Create<T, MockProxy>();
            ((MockProxy)(object)Object).Handler = Invoke;
        }

        public T Object { get; }

        public MockSetup<TResult> Setup<TResult>(Expression<Func<T, TResult>> expression)
        {
            var setup = new MockSetup<TResult>(MockCallMatcher.Create(expression));

            lock (_gate)
            {
                _setups.Add(setup);
            }

            return setup;
        }

        public void Verify<TResult>(Expression<Func<T, TResult>> expression)
        {
            Verify(expression, Times.AtLeastOnce());
        }

        public void Verify<TResult>(Expression<Func<T, TResult>> expression, Func<Times> times)
        {
            Verify(expression, times());
        }

        public void Verify<TResult>(Expression<Func<T, TResult>> expression, Times times)
        {
            var matcher = MockCallMatcher.Create(expression);
            var count = 0;
            string calls;

            lock (_gate)
            {
                foreach (var invocation in _invocations)
                {
                    if (matcher.Matches(invocation.Method, invocation.Arguments) == false)
                    {
                        continue;
                    }

                    invocation.Verified = true;
                    count++;
                }

                calls = Describe(_invocations);
            }

            if (times.Accepts(count) == false)
            {
                throw new MockException($"Expected {times} of {expression}, but saw {count}.{Environment.NewLine}Calls made:{Environment.NewLine}{calls}");
            }
        }

        public void VerifyNoOtherCalls()
        {
            lock (_gate)
            {
                var unverified = _invocations.Where(n => n.Verified == false).ToList();
                if (unverified.Count != 0)
                {
                    throw new MockException($"Calls that were not verified:{Environment.NewLine}{Describe(unverified)}");
                }
            }
        }

        private static string Describe(IReadOnlyCollection<MockInvocation> invocations)
        {
            if (invocations.Count == 0)
            {
                return "  (none)";
            }

            return string.Join(Environment.NewLine, invocations.Select(n => "  " + n));
        }

        private object? Invoke(MethodInfo method, object?[] arguments)
        {
            MockSetup? match = null;

            lock (_gate)
            {
                _invocations.Add(new MockInvocation(method, arguments));

                // The newest matching setup wins, as callers expect when a test narrows an earlier setup
                for (var i = _setups.Count - 1; i >= 0; i--)
                {
                    if (_setups[i].Matcher.Matches(method, arguments) == true)
                    {
                        match = _setups[i];
                        break;
                    }
                }
            }

            match?.CallbackDelegate?.DynamicInvoke(arguments);

            if (match is { HasResult: true })
            {
                return match.Result;
            }

            return DefaultValue(method.ReturnType);
        }

        private static object? DefaultValue(Type type)
        {
            if (type == typeof(void))
            {
                return null;
            }

            if (type == typeof(Task))
            {
                return Task.CompletedTask;
            }

            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
            {
                var resultType = type.GetGenericArguments()[0];
                var fromResult = typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(resultType);
                return fromResult.Invoke(null, [DefaultValue(resultType)]);
            }

            return type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }

    public class MockProxy : DispatchProxy
    {
        internal Func<MethodInfo, object?[], object?>? Handler { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return Handler!(targetMethod!, args ?? []);
        }
    }

    public sealed class MockException : Exception
    {
        public MockException(string message)
            : base(message)
        {
        }
    }

    internal sealed class MockInvocation
    {
        public MockInvocation(MethodInfo method, object?[] arguments)
        {
            Method = method;
            Arguments = arguments;
        }

        public MethodInfo Method { get; }
        public object?[] Arguments { get; }
        public bool Verified { get; set; }

        public override string ToString()
        {
            return $"{Method.Name}({string.Join(", ", Arguments.Select(Format))})";
        }

        private static string Format(object? value)
        {
            if (value is null)
            {
                return "null";
            }

            if (value is string text)
            {
                return $"\"{text}\"";
            }

            if (value is System.Collections.IEnumerable items)
            {
                return "[" + string.Join(", ", items.Cast<object?>().Select(Format)) + "]";
            }

            return value.ToString() ?? "";
        }
    }

    public abstract class MockSetup
    {
        private protected MockSetup(MockCallMatcher matcher)
        {
            Matcher = matcher;
        }

        internal MockCallMatcher Matcher { get; }
        internal Delegate? CallbackDelegate { get; private protected set; }
        internal bool HasResult { get; private protected set; }
        internal object? Result { get; private protected set; }
    }

    public sealed class MockSetup<TResult> : MockSetup
    {
        internal MockSetup(MockCallMatcher matcher)
            : base(matcher)
        {
        }

        public MockSetup<TResult> Returns(TResult value)
        {
            Result = value;
            HasResult = true;
            return this;
        }

        public MockSetup<TResult> Callback(Action callback)
        {
            CallbackDelegate = new Action<object?[]>(_ => callback());
            return this;
        }

        public MockSetup<TResult> Callback<T1>(Action<T1> callback)
        {
            CallbackDelegate = callback;
            return this;
        }

        public MockSetup<TResult> Callback<T1, T2>(Action<T1, T2> callback)
        {
            CallbackDelegate = callback;
            return this;
        }

        public MockSetup<TResult> Callback<T1, T2, T3>(Action<T1, T2, T3> callback)
        {
            CallbackDelegate = callback;
            return this;
        }

        public MockSetup<TResult> Callback<T1, T2, T3, T4>(Action<T1, T2, T3, T4> callback)
        {
            CallbackDelegate = callback;
            return this;
        }
    }

    public static class MockSetupExtensions
    {
        public static MockSetup<Task<TResult>> ReturnsAsync<TResult>(this MockSetup<Task<TResult>> setup, TResult value)
        {
            return setup.Returns(Task.FromResult(value));
        }
    }

    public readonly struct Times
    {
        private readonly int _from;
        private readonly int _to;

        private Times(int from, int to)
        {
            _from = from;
            _to = to;
        }

        public static Times Once()
        {
            return new Times(1, 1);
        }

        public static Times Never()
        {
            return new Times(0, 0);
        }

        public static Times AtLeastOnce()
        {
            return new Times(1, int.MaxValue);
        }

        public static Times Exactly(int count)
        {
            return new Times(count, count);
        }

        internal bool Accepts(int count)
        {
            return count >= _from && count <= _to;
        }

        public override string ToString()
        {
            if (_to == int.MaxValue)
            {
                return $"at least {_from} call(s)";
            }

            return _from == _to ? $"exactly {_from} call(s)" : $"between {_from} and {_to} calls";
        }
    }

    public static class It
    {
        public static TValue IsAny<TValue>()
        {
            return default!;
        }

        public static TValue Is<TValue>(Expression<Func<TValue, bool>> match)
        {
            return default!;
        }
    }

    public sealed class MockCallMatcher
    {
        private readonly MethodInfo _method;
        private readonly Func<object?, bool>[] _arguments;

        private MockCallMatcher(MethodInfo method, Func<object?, bool>[] arguments)
        {
            _method = method;
            _arguments = arguments;
        }

        internal static MockCallMatcher Create(LambdaExpression expression)
        {
            if (expression.Body is not MethodCallExpression call)
            {
                throw new NotSupportedException($"Only method calls can be set up or verified: {expression}");
            }

            var arguments = new Func<object?, bool>[call.Arguments.Count];
            for (var i = 0; i < arguments.Length; i++)
            {
                arguments[i] = CreateArgumentMatcher(call.Arguments[i]);
            }

            return new MockCallMatcher(call.Method, arguments);
        }

        internal bool Matches(MethodInfo method, object?[] arguments)
        {
            if (method != _method || arguments.Length != _arguments.Length)
            {
                return false;
            }

            for (var i = 0; i < arguments.Length; i++)
            {
                if (_arguments[i](arguments[i]) == false)
                {
                    return false;
                }
            }

            return true;
        }

        private static Func<object?, bool> CreateArgumentMatcher(Expression argument)
        {
            var inner = argument;
            while (inner is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
            {
                inner = convert.Operand;
            }

            if (inner is MethodCallExpression { Method.DeclaringType: var declaringType } itCall && declaringType == typeof(It))
            {
                if (itCall.Method.Name == nameof(It.IsAny))
                {
                    return _ => true;
                }

                var predicateExpression = (LambdaExpression)Evaluate(itCall.Arguments[0])!;
                var predicate = predicateExpression.Compile();
                var valueType = itCall.Method.GetGenericArguments()[0];

                return value =>
                {
                    if (value is null ? valueType.IsValueType && Nullable.GetUnderlyingType(valueType) is null : valueType.IsInstanceOfType(value) == false)
                    {
                        return false;
                    }

                    return (bool)predicate.DynamicInvoke(value)!;
                };
            }

            var expected = Evaluate(argument);
            return value => Equals(expected, value);
        }

        private static object? Evaluate(Expression expression)
        {
            if (expression is ConstantExpression constant)
            {
                return constant.Value;
            }

            if (expression is UnaryExpression { NodeType: ExpressionType.Quote } quote)
            {
                return quote.Operand;
            }

            return Expression.Lambda<Func<object?>>(Expression.Convert(expression, typeof(object))).Compile()();
        }
    }
}
