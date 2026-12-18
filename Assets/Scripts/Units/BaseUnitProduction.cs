using System;
using System.Collections.Generic;
using Ironveil.Economy;
using UnityEngine;

/// <summary>
/// The troop production queue of ONE base, on the base root (added on demand by UnitProductionRules.TryStart), so
/// every base produces independently and the queue disappears with the base. Session state only (no save system).
///
/// Orders are paid when started and built ONE AT A TIME in order, in scaled gameplay time (Time.deltaTime, like
/// BaseFlakConstruction: pausing pauses production; time left over after a completion carries into the next order).
/// A finished order deploys its unit through UnitDeployment (gate threshold -> exit -> formation slot); if the gate
/// threshold is still occupied by the previous unit, the finished order waits for the next tick.
/// The component disables itself while empty, so idle bases cost nothing per frame.
///
/// The queue has NO size limit (any number of orders the player can pay for). Every per-frame and per-click query is
/// O(1) whatever the length: orders sit in a FIFO buffer (amortised O(1) add and remove), and the order count per
/// unit type, the total remaining time and the queue's batches (consecutive orders of one type, in FIFO order, for the
/// menu) are kept up to date as orders are added and removed instead of being recounted.
/// Losing the base (ownership) cancels every order and refunds its resources.
///
/// UNIVERSAL QUEUE (2026-12-03): the menus no longer add here directly. Troops are ordered into the base's universal
/// production queue (BaseProductionQueue, ProductionQueueManager), which hands this line ONE already-paid troop when its
/// turn comes (TroopQueueAdapter). When the line empties after a completion it asks the universal queue for the next
/// item at once, so leftover time carries into the next troop. UnitProductionRules.TryStart still adds directly (tests,
/// tools). Every order has a unique <see cref="Order.Serial"/> and a final <see cref="Order.Outcome"/>.
/// </summary>
[DisallowMultipleComponent]
[AddComponentMenu("")]
public sealed class BaseUnitProduction : MonoBehaviour
{
    [Serializable]
    public sealed class Order
    {
        [SerializeField] private UnitDefinition definition;
        [SerializeField] private List<UnitCost> paid;
        [SerializeField] private double elapsedSeconds;
        [SerializeField] private int number;

        [NonSerialized] internal BaseUnitProduction owner;
        private static long nextSerial;

        internal Order(UnitDefinition definition, List<UnitCost> paid, int number)
        {
            this.definition = definition;
            this.paid = paid;
            this.number = number;
            Serial = ++nextSerial;
        }

        /// <summary>Unique for the session: the universal queue's tracking token.</summary>
        public long Serial { get; }
        /// <summary>Pending while queued; Produced, Failed or Cancelled once it left the line.</summary>
        public OrderOutcome Outcome { get; internal set; }

        public UnitDefinition Definition => definition;
        public IReadOnlyList<UnitCost> Paid => paid;
        /// <summary>Running number of the unit on this base (1, 2, ...).</summary>
        public int Number => number;
        public double DurationSeconds => definition != null ? definition.productionSeconds : 0.0;
        public double ElapsedSeconds { get => elapsedSeconds; internal set => elapsedSeconds = value; }
        public double RemainingSeconds => Math.Max(0.0, DurationSeconds - elapsedSeconds);
        public bool IsFinished => elapsedSeconds >= DurationSeconds;
        public float Progress => DurationSeconds <= 0 ? 1f : (float)Math.Min(1.0, elapsedSeconds / DurationSeconds);
        /// <summary>False once the base (its production line) no longer exists.</summary>
        public bool IsLive => owner != null;
        /// <summary>True while the order holds a troop-capacity slot (it has entered production).</summary>
        public bool CapacityReserved { get; internal set; }
    }

    /// <summary>How an order left the line.</summary>
    public enum OrderOutcome { Pending = 0, Produced = 1, Failed = 2, Cancelled = 3 }

    /// <summary>What the production line is doing.</summary>
    public enum ProductionState
    {
        Idle = 0,
        Producing = 1,
        /// <summary>Paused: no local group has room and the Group Limit allows no new one (also a finished unit whose group left).</summary>
        WaitingForCapacity = 2,
        /// <summary>A finished unit waits for the previous one to clear the gate.</summary>
        WaitingForGate = 3,
        /// <summary>A finished unit waits (not spawned) for a safe formation slot.</summary>
        WaitingForFormationSpace = 4,
    }

    /// <summary>Consecutive orders of one unit type in the queue (FIFO), e.g. 300 x Panzerkampfwagen 35(t).</summary>
    public struct Batch
    {
        public UnitDefinition definition;
        public int count;
    }

    private readonly OrderBuffer queue = new OrderBuffer();
    private readonly Dictionary<UnitDefinition, int> countByDefinition = new Dictionary<UnitDefinition, int>();
    private readonly OrderBuffer.Ring<Batch> batches = new OrderBuffer.Ring<Batch>();
    /// <summary>Sum of the full durations of every queued order (the head's elapsed time is subtracted on read).</summary>
    private double totalDurationSeconds;
    private int produced;
    private bool subscribed;
    private int formationVersionSeen = -1;
    private double formationRetryIn;

    /// <summary>What the line is doing now (updated by Tick).</summary>
    public ProductionState State { get; private set; }

    /// <summary>Raised when this base's queue changes (started, completed, cancelled).</summary>
    public static event Action<BaseUnitProduction> Changed;
    /// <summary>Raised when a unit left the production line and started deploying.</summary>
    public static event Action<BaseUnitProduction, GroundUnit> UnitProduced;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetForPlaySession()
    {
        Changed = null;
        UnitProduced = null;
    }

    public IReadOnlyList<Order> Queue => queue;
    public int Count => queue.Count;
    public Order Current => queue.Count > 0 ? queue[0] : null;
    public int ProducedCount => produced;
    public double CurrentRemainingSeconds => queue.Count > 0 ? queue[0].RemainingSeconds : 0.0;

    /// <summary>Time until the whole queue is finished (current order's remaining time + every waiting order). O(1).</summary>
    public double QueueRemainingSeconds =>
        queue.Count == 0 ? 0.0 : Math.Max(0.0, totalDurationSeconds - Math.Min(queue[0].ElapsedSeconds, queue[0].DurationSeconds));

    /// <summary>Number of batches (runs of one unit type) in the queue.</summary>
    public int BatchCount => batches.Count;

    /// <summary>Batch <paramref name="index"/> in FIFO order (0 = the batch in production). The first batch's count includes the current order.</summary>
    public Batch GetBatch(int index) => batches[index];

    public BaseController Controller => GetComponent<BaseController>();

    /// <summary>Orders of <paramref name="definition"/> in the queue (current included). O(1).</summary>
    public int CountOf(UnitDefinition definition) =>
        definition != null && countByDefinition.TryGetValue(definition, out int n) ? n : 0;

    internal Order Enqueue(UnitDefinition definition, List<UnitCost> paid)
    {
        var order = new Order(definition, paid, produced + queue.Count + 1) { owner = this };
        queue.Add(order);
        totalDurationSeconds += order.DurationSeconds;
        if (definition != null) countByDefinition[definition] = CountOf(definition) + 1;
        if (batches.Count > 0 && batches[batches.Count - 1].definition == definition)
        {
            Batch last = batches[batches.Count - 1];
            last.count++;
            batches[batches.Count - 1] = last;
        }
        else
        {
            batches.Add(new Batch { definition = definition, count = 1 });
        }

        enabled = true;
        Subscribe();
        Raise();
        return order;
    }

    private void OnEnable() => Subscribe();

    private void OnDisable()
    {
        // Disabled while idle; stay subscribed so an ownership change still clears a queue.
    }

    private void OnDestroy()
    {
        if (subscribed) BaseController.OwnerChanged -= OnOwnerChanged;
        subscribed = false;
        // The base is gone: its order in production no longer holds troop capacity.
        for (int i = 0; i < queue.Count; i++)
        {
            if (queue[i].CapacityReserved) TroopGroups.ReleaseReservation(queue[i]);
            queue[i].Outcome = OrderOutcome.Cancelled;
            queue[i].owner = null;
        }
    }

    private void Subscribe()
    {
        if (subscribed) return;
        BaseController.OwnerChanged += OnOwnerChanged;
        subscribed = true;
    }

    private int carriedFrame = -1;

    private void Update()
    {
        if (queue.Count == 0) { enabled = false; return; }
        if (carriedFrame == Time.frameCount) return; // this frame's time already arrived as a Flak's leftover
        Tick(Time.deltaTime);
    }

    /// <summary>
    /// Universal queue hand-off: the leftover of a Flak that finished before the end of its tick goes to the troop that
    /// started next, so no gameplay time is lost or counted twice (this frame's own Update is then skipped).
    /// </summary>
    public int TickCarried(double seconds)
    {
        if (Application.isPlaying) carriedFrame = Time.frameCount;
        return Tick(seconds);
    }

    /// <summary>
    /// Advances production by <paramref name="seconds"/>; returns how many units were deployed. Update calls it with
    /// Time.deltaTime; tests call it directly.
    ///
    /// The head order enters production only with a troop-capacity slot (TroopGroups.TryReserve); while the player's
    /// troops + orders in production fill Group Limit x troops per group, the queue pauses (WaitingForCapacity) with
    /// every order kept, nothing charged again, and resumes on its own as soon as a slot is free. A finished order
    /// deploys when the gate is clear and a formation slot is reserved; otherwise it stays pending at the head
    /// (WaitingForGate / WaitingForFormationSpace) and is retried - promptly when a slot is freed.
    /// </summary>
    public int Tick(double seconds)
    {
        if (queue.Count == 0 || !(seconds >= 0.0) || double.IsInfinity(seconds)) return 0;
        int completed = 0;
        double budget = seconds;
        ProductionState before = State;
        while (queue.Count > 0)
        {
            Order head = queue[0];
            if (!head.CapacityReserved)
            {
                if (!TroopGroups.TryReserve(head, head.Definition, Controller)) { State = ProductionState.WaitingForCapacity; break; }
                head.CapacityReserved = true;
            }

            double need = head.RemainingSeconds;
            if (budget + 1e-6 < need) // tolerance: 54.9 s + 0.1 s completes a 55 s order despite rounding
            {
                head.ElapsedSeconds += budget;
                State = ProductionState.Producing;
                break;
            }

            head.ElapsedSeconds = head.DurationSeconds;
            budget -= need;

            if (State == ProductionState.WaitingForFormationSpace && formationVersionSeen == BaseFormation.GlobalVersion)
            {
                formationRetryIn -= seconds;
                if (formationRetryIn > 0.0) break; // nothing was freed and the retry interval has not passed
            }

            // The group it was to join may have left the base meanwhile (TroopGroups assembly radius): without a local place
            // or a free group the finished troop waits inside; it never follows a distant group.
            if (!TroopGroups.CanAdmit(head, out TroopGroups.Group joins)) { State = ProductionState.WaitingForCapacity; break; }

            UnitDeployment.Outcome outcome = TryComplete(head, joins);
            if (outcome == UnitDeployment.Outcome.GateBusy) { State = ProductionState.WaitingForGate; break; }
            if (outcome == UnitDeployment.Outcome.NoFormationSlot)
            {
                State = ProductionState.WaitingForFormationSpace;
                formationVersionSeen = BaseFormation.GlobalVersion;
                formationRetryIn = UnitDeploymentSettings.Current.formationRetrySeconds;
                break;
            }

            completed++;
            if (queue.Count == 0)
            {
                FeedFromUniversalQueue(); // the next troop starts now and gets the leftover time in this loop
                if (queue.Count == 0)
                {
                    // The next item is not a troop (a Flak, or nothing): it receives the leftover time.
                    State = ProductionState.Idle;
                    ProductionQueueManager.CarryLeftover(Controller, ProductionType.Troop, budget);
                    break;
                }
            }

            State = queue.Count > 0 ? ProductionState.Producing : ProductionState.Idle;
        }

        if (queue.Count == 0) State = ProductionState.Idle;
        if (completed > 0 || State != before) Raise();
        return completed;
    }

    private UnitDeployment.Outcome TryComplete(Order order, TroopGroups.Group joins)
    {
        BaseController controller = Controller;
        UnitDeployment.Outcome outcome = UnitDeployment.TryDeploy(controller, order.Definition, joins, out GroundUnit unit);
        if (outcome == UnitDeployment.Outcome.GateBusy || outcome == UnitDeployment.Outcome.NoFormationSlot) return outcome;

        RemoveHead(order);
        order.owner = null;
        order.Outcome = outcome == UnitDeployment.Outcome.Deployed ? OrderOutcome.Produced : OrderOutcome.Failed;
        if (outcome != UnitDeployment.Outcome.Deployed)
        {
            // The unit cannot exist (no prefab / no entrance): give the resources and the capacity slot back.
            TroopGroups.ReleaseReservation(order);
            order.CapacityReserved = false;
            UnitProductionRules.Refund(ResourceManager.Instance, order.Paid, this);
            Debug.LogWarning($"{name}: {order.Definition?.displayName} could not be deployed ({outcome}); its resources were refunded.", this);
            return outcome;
        }

        TroopGroups.Admit(unit, order); // the capacity slot becomes group membership
        TroopUsage.Track(unit, order.Paid); // its Military stays in use until it is destroyed or removed
        order.CapacityReserved = false;
        produced++;
        UnitProduced?.Invoke(this, unit);
        return outcome;
    }

    /// <summary>True when the head order has entered production (it holds a capacity slot and its timer runs).</summary>
    public bool CurrentInProduction => queue.Count > 0 && queue[0].CapacityReserved;

    /// <summary>
    /// Half-Time Builds (HalfTimeBuilds.TryAccelerateTroop): halves the CURRENT remaining time of the order in production
    /// (only that order; the orders behind it keep their full time). False when nothing is in production or no time is
    /// left (a finished unit waiting for the gate or formation space cannot be accelerated).
    /// </summary>
    public bool TryHalveCurrentRemaining(out double remainingBefore, out double remainingAfter)
    {
        remainingBefore = remainingAfter = 0.0;
        if (!CurrentInProduction) return false;
        Order head = queue[0];
        double remaining = head.RemainingSeconds;
        if (!(remaining > 0.0) || double.IsInfinity(remaining)) return false;
        remainingBefore = remaining;
        double target = HalfTimeBuildRules.HalvedRemaining(remaining);
        head.ElapsedSeconds = Math.Min(head.DurationSeconds, head.DurationSeconds - target);
        remainingAfter = head.RemainingSeconds;
        Raise();
        return true;
    }

    /// <summary>
    /// Cancels every order that has NOT entered production and refunds each one's full cost; the order in production (if
    /// any) keeps its capacity slot and finishes normally. Returns the number cancelled.
    /// </summary>
    public int CancelWaiting()
    {
        int keep = CurrentInProduction ? 1 : 0;
        int n = queue.Count - keep;
        if (n <= 0) return 0;
        ResourceManager resources = ResourceManager.Instance;
        Order head = keep == 1 ? queue[0] : null;
        for (int i = keep; i < queue.Count; i++)
        {
            UnitProductionRules.Refund(resources, queue[i].Paid, this);
            queue[i].owner = null;
            queue[i].Outcome = OrderOutcome.Cancelled;
        }

        queue.Clear();
        countByDefinition.Clear();
        batches.Clear();
        totalDurationSeconds = 0.0;
        if (head != null)
        {
            queue.Add(head);
            totalDurationSeconds = head.DurationSeconds;
            if (head.Definition != null) countByDefinition[head.Definition] = 1;
            batches.Add(new Batch { definition = head.Definition, count = 1 });
        }
        else State = ProductionState.Idle;

        Raise();
        return n;
    }

    /// <summary>Cancels every order and refunds what each cost. Returns the number cancelled.</summary>
    public int CancelAll()
    {
        int n = queue.Count;
        if (n == 0) return 0;
        ResourceManager resources = ResourceManager.Instance;
        for (int i = 0; i < n; i++)
        {
            UnitProductionRules.Refund(resources, queue[i].Paid, this);
            if (queue[i].CapacityReserved) TroopGroups.ReleaseReservation(queue[i]);
            queue[i].CapacityReserved = false;
            queue[i].owner = null;
            queue[i].Outcome = OrderOutcome.Cancelled;
        }

        queue.Clear();
        State = ProductionState.Idle;
        countByDefinition.Clear();
        batches.Clear();
        totalDurationSeconds = 0.0;
        Raise();
        return n;
    }

    /// <summary>
    /// Cancel (universal queue, ProductionQueueManager.CancelActive): takes the HEAD order off the line WITHOUT any
    /// refund (the caller refunds 90% of what it paid), frees its capacity slot and marks it Cancelled. The orders
    /// behind it are untouched. Null when the line is empty or <paramref name="expectedSerial"/> is not the head.
    /// </summary>
    internal Order RemoveHeadForCancel(long expectedSerial)
    {
        if (queue.Count == 0 || queue[0].Serial != expectedSerial) return null;
        Order head = queue[0];
        RemoveHead(head);
        if (head.CapacityReserved) TroopGroups.ReleaseReservation(head);
        head.CapacityReserved = false;
        head.owner = null;
        head.Outcome = OrderOutcome.Cancelled;
        State = queue.Count > 0 ? ProductionState.Producing : ProductionState.Idle;
        Raise();
        return head;
    }

    /// <summary>
    /// Reserves the head order's troop-capacity slot now (the universal queue hands over a troop only when
    /// TroopGroups.AvailableFor allows it, so this succeeds at once). False when nothing could be reserved.
    /// </summary>
    internal bool ReserveHead()
    {
        if (queue.Count == 0) return false;
        Order head = queue[0];
        if (head.CapacityReserved) return true;
        if (!TroopGroups.TryReserve(head, head.Definition, Controller)) { State = ProductionState.WaitingForCapacity; return false; }
        head.CapacityReserved = true;
        State = ProductionState.Producing;
        return true;
    }

    /// <summary>Asks the base's universal queue to hand over its next item now (synchronously), if it has one.</summary>
    private void FeedFromUniversalQueue()
    {
        BaseController controller = Controller;
        if (controller != null && ProductionQueueManager.GetQueue(controller) != null) ProductionQueueManager.Process(controller);
    }

    /// <summary>Takes the head order (the one just completed) off the queue and updates the running totals.</summary>
    private void RemoveHead(Order order)
    {
        queue.RemoveFirst();
        totalDurationSeconds -= order.DurationSeconds;
        if (queue.Count == 0) totalDurationSeconds = 0.0; // no floating-point residue on an empty queue
        UnitDefinition definition = order.Definition;
        if (definition != null)
        {
            int left = CountOf(definition) - 1;
            if (left > 0) countByDefinition[definition] = left;
            else countByDefinition.Remove(definition);
        }

        if (batches.Count > 0)
        {
            Batch first = batches[0];
            first.count--;
            if (first.count > 0) batches[0] = first;
            else batches.RemoveFirst();
        }
    }

    private void OnOwnerChanged(BaseController controller, string from, string to)
    {
        if (this == null)
        {
            // Destroyed without OnDestroy (edit mode never runs it): drop the stale subscription.
            BaseController.OwnerChanged -= OnOwnerChanged;
            return;
        }

        if (controller == null || controller.gameObject != gameObject) return;
        if (from == BaseController.PlayerOwnerId && to != BaseController.PlayerOwnerId) CancelAll();
    }

    private void Raise()
    {
        Action<BaseUnitProduction> handlers = Changed;
        if (handlers == null) return;
        foreach (Delegate d in handlers.GetInvocationList())
        {
            try { ((Action<BaseUnitProduction>)d)(this); }
            catch (Exception e) { Debug.LogException(e, this); }
        }
    }
}

/// <summary>
/// FIFO buffer of production orders with amortised O(1) add and remove-first and O(1) indexed reads (a growable
/// ring), so a queue of thousands of orders costs nothing extra per frame or per completion.
/// </summary>
internal sealed class OrderBuffer : IReadOnlyList<BaseUnitProduction.Order>
{
    private readonly Ring<BaseUnitProduction.Order> ring = new Ring<BaseUnitProduction.Order>();

    public int Count => ring.Count;
    public BaseUnitProduction.Order this[int index] => ring[index];
    public void Add(BaseUnitProduction.Order order) => ring.Add(order);
    public void RemoveFirst() => ring.RemoveFirst();
    public void Clear() => ring.Clear();

    public IEnumerator<BaseUnitProduction.Order> GetEnumerator()
    {
        for (int i = 0; i < ring.Count; i++) yield return ring[i];
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Growable circular buffer (no size limit; capacity doubles as needed).</summary>
    internal sealed class Ring<T>
    {
        private T[] items = new T[8];
        private int head;
        private int count;

        public int Count => count;

        public T this[int index]
        {
            get
            {
                if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
                return items[(head + index) % items.Length];
            }
            set
            {
                if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
                items[(head + index) % items.Length] = value;
            }
        }

        public void Add(T item)
        {
            if (count == items.Length)
            {
                var grown = new T[items.Length * 2];
                for (int i = 0; i < count; i++) grown[i] = items[(head + i) % items.Length];
                items = grown;
                head = 0;
            }

            items[(head + count) % items.Length] = item;
            count++;
        }

        public void RemoveFirst()
        {
            if (count == 0) return;
            items[head] = default; // release the reference
            head = (head + 1) % items.Length;
            count--;
            if (count == 0) head = 0;
        }

        public void Clear()
        {
            Array.Clear(items, 0, items.Length);
            head = 0;
            count = 0;
        }
    }
}
