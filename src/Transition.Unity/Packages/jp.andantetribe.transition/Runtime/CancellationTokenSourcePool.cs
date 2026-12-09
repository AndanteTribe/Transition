#nullable enable

using System;
using System.Threading;
using UnityEngine.Pool;

namespace Transition
{
    internal static class CancellationTokenSourcePool
    {
        private static readonly ObjectPool<CancellationTokenSource> s_pool
            = new(static () => new CancellationTokenSource(), actionOnDestroy: static cts => cts.Dispose());

        public static PoolScope Rent(CancellationToken cancellationToken, out CancellationTokenSource result)
        {
            var source = s_pool.Get();

            try
            {
                var registration = cancellationToken.UnsafeRegister(static state =>
                    ((CancellationTokenSource)state!).Cancel(), source);
                result = source;
                return new PoolScope(source, registration);
            }
            catch
            {
                Return(source);
                throw;
            }
        }

        public static void Return(CancellationTokenSource cts)
        {
            if (cts.IsCancellationRequested)
            {
                cts.Dispose();
                return;
            }
            s_pool.Release(cts);
        }

        public readonly struct PoolScope : IDisposable
        {
            private readonly CancellationTokenSource _source;
            private readonly CancellationTokenRegistration _registration;

            internal PoolScope(CancellationTokenSource source, CancellationTokenRegistration registration)
            {
                _source = source;
                _registration = registration;
            }

            void IDisposable.Dispose()
            {
                _registration.Dispose();
                Return(_source);
            }
        }
    }
}