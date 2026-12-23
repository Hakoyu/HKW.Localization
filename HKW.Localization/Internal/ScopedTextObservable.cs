namespace HKW.Localization.Internal;

/// <summary>
/// 作用域响应式文本流 (先订阅后推送初始值, 无锁退订避免 AB-BA 死锁)
/// </summary>
internal sealed class ScopedTextObservable : IObservable<string>
{
    private readonly LocalizationScope _scope;
    private readonly Func<string> _valueFactory;

    public ScopedTextObservable(LocalizationScope scope, Func<string> valueFactory)
    {
        _scope = scope;
        _valueFactory = valueFactory;
    }

    public IDisposable Subscribe(IObserver<string> observer)
    {
        if (observer is null)
            throw new ArgumentNullException(nameof(observer));

        var gate = new object();
        var disposed = 0;

        void Handler(object? sender, CultureChangedEventArgs e)
        {
            if (Volatile.Read(ref disposed) != 0)
                return;

            lock (gate)
            {
                if (Volatile.Read(ref disposed) != 0)
                    return;
                observer.OnNext(_valueFactory());
            }
        }

        // 先订阅再推送初始值, 防止订阅与推送之间发生并发文化切换导致漏推送; 若首值求值或 OnNext 抛错则立即撤销订阅
        lock (gate)
        {
            _scope.CultureChanged += Handler;
            try
            {
                if (Volatile.Read(ref disposed) == 0)
                    observer.OnNext(_valueFactory());
            }
            catch
            {
                Interlocked.Exchange(ref disposed, 1);
                _scope.CultureChanged -= Handler;
                throw;
            }
        }

        return new Unsubscriber(_scope, Handler, () => Interlocked.Exchange(ref disposed, 1));
    }

    private sealed class Unsubscriber : IDisposable
    {
        private LocalizationScope? _scope;
        private EventHandler<CultureChangedEventArgs>? _handler;
        private Action? _onDispose;
        private int _disposed;

        public Unsubscriber(
            LocalizationScope scope,
            EventHandler<CultureChangedEventArgs> handler,
            Action onDispose
        )
        {
            _scope = scope;
            _handler = handler;
            _onDispose = onDispose;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            var onDispose = _onDispose;
            var scope = _scope;
            var handler = _handler;
            _onDispose = null;
            _scope = null;
            _handler = null;

            onDispose?.Invoke();
            if (scope is not null && handler is not null)
                scope.CultureChanged -= handler;
        }
    }
}
