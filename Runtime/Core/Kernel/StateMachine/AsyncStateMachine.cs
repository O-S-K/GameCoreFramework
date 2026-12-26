using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace GameCore.Kernel
{
    public interface IState
    {
        UniTask EnterAsync(CancellationToken ct);
        UniTask ExitAsync(CancellationToken ct);
    }

    public interface IState<in TPayload> : IState
    {
        UniTask EnterAsync(TPayload payload, CancellationToken ct);
    }

    public readonly struct StateChangedEvent : IEvent
    {
        public readonly Type PreviousState;
        public readonly Type CurrentState;

        public StateChangedEvent(Type previousState, Type currentState)
        {
            PreviousState = previousState;
            CurrentState = currentState;
        }
    }

    public interface IStateMachine : ITickable, IFixedTickable, ILateTickable, IDisposable
    {
        IState CurrentState { get; }
        bool IsTransitioning { get; }
        void AddState<TState>(TState state) where TState : class, IState;
        UniTask ChangeStateAsync<TState>(CancellationToken ct = default) where TState : class, IState;
        UniTask ChangeStateAsync<TState, TPayload>(TPayload payload, CancellationToken ct = default)
            where TState : class, IState<TPayload>;
    }

    /// <summary>
    /// Explicit, reflection-free async state machine forwarding Tick/FixedTick/LateTick to the active state.
    /// Safely queues transitions requested from inside EnterAsync (e.g. Cutscene/Resolve/RoundEnd states) without recursion.
    /// </summary>
    public sealed class AsyncStateMachine : IStateMachine
    {
        private sealed class PendingTransition
        {
            public IState NextState;
            public Func<CancellationToken, UniTask> EnterAction;
            public CancellationToken Token;
            public UniTaskCompletionSource Completion;
        }

        private readonly Dictionary<Type, IState> _states = new(8);
        private readonly Queue<PendingTransition> _pendingQueue = new(4);
        private readonly IEventBus _eventBus;

        public IState CurrentState { get; private set; }
        public bool IsTransitioning { get; private set; }

        public AsyncStateMachine(IEventBus eventBus = null)
        {
            _eventBus = eventBus;
        }

        public void AddState<TState>(TState state) where TState : class, IState
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            _states[typeof(TState)] = state;
        }

        public UniTask ChangeStateAsync<TState>(CancellationToken ct = default) where TState : class, IState
        {
            var next = GetStateOrThrow<TState>();
            return EnqueueOrRunTransitionAsync(next, token => next.EnterAsync(token), ct);
        }

        public UniTask ChangeStateAsync<TState, TPayload>(TPayload payload, CancellationToken ct = default)
            where TState : class, IState<TPayload>
        {
            var next = GetStateOrThrow<TState>();
            return EnqueueOrRunTransitionAsync(next, token => next.EnterAsync(payload, token), ct);
        }

        public void Tick(float deltaTime)
        {
            if (!IsTransitioning && CurrentState is ITickable tickable)
                tickable.Tick(deltaTime);
        }

        public void FixedTick(float fixedDeltaTime)
        {
            if (!IsTransitioning && CurrentState is IFixedTickable fixedTickable)
                fixedTickable.FixedTick(fixedDeltaTime);
        }

        public void LateTick(float deltaTime)
        {
            if (!IsTransitioning && CurrentState is ILateTickable lateTickable)
                lateTickable.LateTick(deltaTime);
        }

        public void Dispose()
        {
            while (_pendingQueue.Count > 0)
                _pendingQueue.Dequeue().Completion?.TrySetCanceled();

            foreach (var state in _states.Values)
            {
                if (state is IDisposable d)
                    d.Dispose();
            }
            _states.Clear();
            CurrentState = null;
        }

        private TState GetStateOrThrow<TState>() where TState : class, IState
        {
            if (!_states.TryGetValue(typeof(TState), out var raw))
                throw new InvalidOperationException(
                    $"[AsyncStateMachine] State '{typeof(TState).Name}' is not registered. Call AddState<{typeof(TState).Name}>() first.");
            return (TState)raw;
        }

        private UniTask EnqueueOrRunTransitionAsync(
            IState next,
            Func<CancellationToken, UniTask> enterAction,
            CancellationToken ct)
        {
            if (IsTransitioning)
            {
                var tcs = new UniTaskCompletionSource();
                _pendingQueue.Enqueue(new PendingTransition
                {
                    NextState = next,
                    EnterAction = enterAction,
                    Token = ct,
                    Completion = tcs
                });
                return tcs.Task;
            }

            return RunTransitionLoopAsync(new PendingTransition
            {
                NextState = next,
                EnterAction = enterAction,
                Token = ct
            });
        }

        private async UniTask RunTransitionLoopAsync(PendingTransition current)
        {
            IsTransitioning = true;
            ExceptionDispatchInfo callerError = null;
            try
            {
                while (current != null)
                {
                    var previous = CurrentState;
                    try
                    {
                        if (previous != null)
                            await previous.ExitAsync(current.Token);

                        CurrentState = current.NextState;
                        await current.EnterAction(current.Token);

                        _eventBus?.Publish(new StateChangedEvent(previous?.GetType(), current.NextState.GetType()), sticky: true);
                        current.Completion?.TrySetResult();
                    }
                    catch (OperationCanceledException ex)
                    {
                        current.Completion?.TrySetCanceled(current.Token);
                        if (current.Completion == null) callerError = ExceptionDispatchInfo.Capture(ex);
                    }
                    catch (Exception ex)
                    {
                        current.Completion?.TrySetException(ex);
                        if (current.Completion == null) callerError = ExceptionDispatchInfo.Capture(ex);
                    }

                    // Queued transitions still run after an error; left behind they would run after some later, unrelated transition.
                    current = _pendingQueue.Count > 0 ? _pendingQueue.Dequeue() : null;
                }
            }
            finally
            {
                IsTransitioning = false;
            }
            callerError?.Throw();
        }
    }
}
