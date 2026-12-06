using System.Text.Encodings.Web;
using System.Text.Json;
using AgenticWorkflow.Core.Events;
using AgenticWorkflow.Core.Gates;
using AgenticWorkflow.Core.Identity;
using AgenticWorkflow.Core.Lifecycle;
using AgenticWorkflow.Core.Roles;

namespace AgenticWorkflow.Persistence.Sqlite.Serialization;

/// <summary>A serialized event payload together with the two values that make it self-describing on disk.</summary>
internal readonly record struct EncodedPayload(string Kind, int SchemaVersion, string Json);

/// <summary>
/// The persistence contract for Core domain events: <c>(event_kind, payload_schema_version, payload_json)</c> in
/// both directions. Every Core event type is handled explicitly; an event type or stored kind/version this codec
/// does not know fails loudly and is never skipped or approximated.
/// <para>
/// A payload version is read exactly when this build writes it. To change a shape, give it a new version: a row of a
/// version that is not read is reported as unsupported, never converted or completed with defaults. A <c>gate_opened</c>
/// row has the version of the gate it holds, so the same rule holds gate by gate.
/// </para>
/// </summary>
internal static class EventCodec
{
    /// <summary>The payload schema version of every event kind that has no constant of its own here.</summary>
    public const int CurrentPayloadVersion = 1;

    /// <summary>
    /// <c>implementation_revision_recorded</c> and <c>no_change_reported</c> are written at version 2: an implementation revision identifies the specification
    /// artifacts beside it, which a reader that does not know of them must not drop.
    /// </summary>
    public const int ImplementationPayloadVersion = 2;

    /// <summary>
    /// <c>gate_opened</c> of every gate but a HOW is written at version 2: a WHAT gate identifies specification files and carries a decision surface instead of
    /// their text.
    /// </summary>
    public const int GateOpenedPayloadVersion = 2;

    /// <summary>
    /// <c>gate_opened</c> of a HOW gate is written at version 3: it identifies design files and the intent they were designed against. A reader that knows only
    /// version 2 stops at such a gate, and no earlier gate.
    /// </summary>
    public const int HowGateOpenedPayloadVersion = 3;

    /// <summary><c>reclassification_recorded</c> is written at version 2: it identifies the specification artifacts it was accepted over and who found the reason.</summary>
    public const int ReclassificationPayloadVersion = 2;

    /// <summary><c>task_created</c> is written at version 8: the task, what the human required of it and its execution strategy.</summary>
    public const int TaskCreatedPayloadVersion = 8;

    /// <summary><c>verification_recorded</c> is written at version 3: each check carries its provenance and the reason it was reused or executed.</summary>
    public const int VerificationPayloadVersion = 3;

    /// <summary><c>proof_recorded</c> is written at version 2: it holds the observations its claims cite, each under a stable evidence id. Version 1 cited commands by number and is not read.</summary>
    public const int ProofPayloadVersion = 2;

    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static IReadOnlyCollection<string> SupportedKinds { get; } =
    [
        EventKinds.TaskCreated,
        EventKinds.WorkflowStateChanged,
        EventKinds.SemanticRevisionCreated,
        EventKinds.ImplementationRevisionRecorded,
        EventKinds.RoleBound,
        EventKinds.AuthorityEnvelopeChanged,
        EventKinds.PolicyDecisionRecorded,
        EventKinds.VerificationRecorded,
        EventKinds.GateOpened,
        EventKinds.GateDecided,
        EventKinds.ReclassificationRecorded,
        EventKinds.ReviewRequested,
        EventKinds.ReviewRecorded,
        EventKinds.ProofContractRecorded,
        EventKinds.ProofRecorded,
        EventKinds.ExecutionDelegated,
        EventKinds.ExecutionReturned,
        EventKinds.RoleRebound,
        EventKinds.RoleMaterialized,
        EventKinds.NoChangeReported,
    ];

    public static EncodedPayload Encode(DomainEvent payload) => payload switch
    {
        TaskCreated e => Write(EventKinds.TaskCreated, new TaskCreatedV8
        {
            Intent = e.Intent,
            CompletionBoundary = e.CompletionBoundary.Value,
            InitialSemanticRevision = PayloadMapper.ToDto(e.InitialSemanticRevision),
            Acceptance = PayloadMapper.AcceptanceName(e.Acceptance),
            WhatRequired = e.WhatRequired,
            HowRequired = e.HowRequired,
            ReviewRequired = e.ReviewRequired,
            ProveRequired = e.ProveRequired,
            ExecutionStrategy = PayloadMapper.StrategyName(e.ExecutionStrategy),
        }),
        WorkflowStateChanged e => Write(EventKinds.WorkflowStateChanged, new WorkflowStateChangedV1
        {
            From = PayloadMapper.StateName(e.From),
            To = PayloadMapper.StateName(e.To),
            Reason = e.Reason,
        }),
        SemanticRevisionCreated e => Write(EventKinds.SemanticRevisionCreated, new SemanticRevisionCreatedV1
        {
            Revision = PayloadMapper.ToDto(e.Revision),
        }),
        ImplementationRevisionRecorded e => Write(EventKinds.ImplementationRevisionRecorded, new ImplementationRevisionRecordedV2
        {
            Revision = PayloadMapper.ToDto(e.Revision),
        }),
        RoleBound e => Write(EventKinds.RoleBound, new RoleBoundV1
        {
            Binding = PayloadMapper.ToDto(e.Binding),
        }),
        RoleRebound e => Write(EventKinds.RoleRebound, new RoleReboundV1
        {
            Binding = PayloadMapper.ToDto(e.Binding),
            PreviousProfile = e.PreviousProfile.Value,
            Origin = PayloadMapper.BindingChangeOriginName(e.Origin),
        }),
        RoleMaterialized e => Write(EventKinds.RoleMaterialized, new RoleMaterializedV1
        {
            Role = e.Instance.Role.Value,
            Profile = e.Instance.Profile.Value,
            Session = e.Instance.Session,
        }),
        AuthorityEnvelopeChanged e => Write(EventKinds.AuthorityEnvelopeChanged, new AuthorityEnvelopeChangedV1
        {
            SemanticRevisionId = PayloadMapper.Text(e.SemanticRevisionId.Value),
            Envelope = PayloadMapper.ToDto(e.Envelope),
            Reason = e.Reason,
        }),
        PolicyDecisionRecorded e => Write(EventKinds.PolicyDecisionRecorded, new PolicyDecisionRecordedV1
        {
            Decision = PayloadMapper.ToDto(e.Decision),
        }),
        VerificationRecorded e => Write(EventKinds.VerificationRecorded, new VerificationRecordedV3
        {
            Run = PayloadMapper.ToDto(e.Run),
        }),
        GateOpened e => Write(EventKinds.GateOpened, VersionOf(e.Gate), new GateOpenedPayload
        {
            Gate = PayloadMapper.ToDto(e.Gate),
        }),
        GateDecided e => Write(EventKinds.GateDecided, new GateDecidedV1
        {
            Decision = PayloadMapper.ToDto(e.Decision),
        }),
        ReclassificationRecorded e => Write(EventKinds.ReclassificationRecorded, new ReclassificationRecordedV2
        {
            Reclassification = PayloadMapper.ToDto(e.Reclassification),
            Revision = PayloadMapper.ToDto(e.Revision),
        }),
        NoChangeReported e => Write(EventKinds.NoChangeReported, new NoChangeReportedV2
        {
            Disposition = PayloadMapper.ToDto(e.Disposition),
            Revision = PayloadMapper.ToDto(e.Revision),
        }),
        ReviewRequested e => Write(EventKinds.ReviewRequested, new ReviewRequestedV1
        {
            Request = PayloadMapper.ToDto(e.Request),
        }),
        ProofContractRecorded e => Write(EventKinds.ProofContractRecorded, new ProofContractRecordedV1
        {
            Contract = PayloadMapper.ToDto(e.Contract),
        }),
        ExecutionDelegated e => Write(EventKinds.ExecutionDelegated, new ExecutionDelegatedV1
        {
            Delegation = PayloadMapper.ToDto(e.Delegation),
        }),
        ExecutionReturned e => Write(EventKinds.ExecutionReturned, new ExecutionReturnedV1
        {
            Handback = PayloadMapper.ToDto(e.Handback),
        }),
        ProofRecorded e => Write(EventKinds.ProofRecorded, new ProofRecordedV2
        {
            Proof = PayloadMapper.ToDto(e.Proof),
        }),
        ReviewRecorded e => Write(EventKinds.ReviewRecorded, new ReviewRecordedV1
        {
            Review = PayloadMapper.ToDto(e.Review),
        }),
        _ => throw new NotSupportedException(
            $"The persistence codec does not support event type '{payload.GetType().Name}'. Add it to EventCodec before persisting it."),
    };

    /// <summary>
    /// Decodes a stored payload. <paramref name="taskId"/> and <paramref name="sequence"/> only label errors.
    /// Anything unreadable raises <see cref="EventStoreCorruptionException"/>.
    /// </summary>
    public static DomainEvent Decode(TaskId taskId, long sequence, string kind, int schemaVersion, string json)
    {
        if (!SupportedKinds.Contains(kind))
            throw new EventStoreCorruptionException($"Unknown event kind '{kind}'.", taskId, sequence);

        var readable = ReadableVersions(kind);
        if (!readable.Contains(schemaVersion))
            throw new EventStoreCorruptionException(
                $"Unsupported payload schema version {schemaVersion} for event kind '{kind}' (this build reads version {string.Join(" or ", readable)}).",
                taskId,
                sequence);

        try
        {
            return kind switch
            {
                EventKinds.TaskCreated => Read<TaskCreatedV8>(json, dto => new TaskCreated(
                    dto.Intent,
                    new(dto.CompletionBoundary),
                    PayloadMapper.ToDomain(dto.InitialSemanticRevision),
                    PayloadMapper.ParseAcceptance(dto.Acceptance),
                    WhatRequired: dto.WhatRequired,
                    HowRequired: dto.HowRequired,
                    ReviewRequired: dto.ReviewRequired,
                    ProveRequired: dto.ProveRequired,
                    ExecutionStrategy: PayloadMapper.ParseStrategy(dto.ExecutionStrategy))),
                EventKinds.WorkflowStateChanged => Read<WorkflowStateChangedV1>(json, dto => new WorkflowStateChanged(
                    PayloadMapper.ParseState(dto.From),
                    PayloadMapper.ParseState(dto.To),
                    dto.Reason)),
                EventKinds.SemanticRevisionCreated => Read<SemanticRevisionCreatedV1>(json, dto =>
                    new SemanticRevisionCreated(PayloadMapper.ToDomain(dto.Revision))),
                EventKinds.ImplementationRevisionRecorded => Read<ImplementationRevisionRecordedV2>(json, dto =>
                    new ImplementationRevisionRecorded(PayloadMapper.ToDomain(dto.Revision))),
                EventKinds.RoleBound => Read<RoleBoundV1>(json, dto =>
                    new RoleBound(PayloadMapper.ToDomain(dto.Binding))),
                EventKinds.RoleRebound => Read<RoleReboundV1>(json, dto => new RoleRebound(
                    PayloadMapper.ToDomain(dto.Binding),
                    new ProfileId(dto.PreviousProfile),
                    PayloadMapper.ParseBindingChangeOrigin(dto.Origin))),
                EventKinds.RoleMaterialized => Read<RoleMaterializedV1>(json, dto =>
                    new RoleMaterialized(new RoleInstance(new RoleId(dto.Role), new ProfileId(dto.Profile), dto.Session))),
                EventKinds.AuthorityEnvelopeChanged => Read<AuthorityEnvelopeChangedV1>(json, dto =>
                    new AuthorityEnvelopeChanged(
                        new SemanticRevisionId(PayloadMapper.ParseGuid(dto.SemanticRevisionId)),
                        PayloadMapper.ToDomain(dto.Envelope),
                        dto.Reason)),
                EventKinds.PolicyDecisionRecorded => Read<PolicyDecisionRecordedV1>(json, dto =>
                    new PolicyDecisionRecorded(PayloadMapper.ToDomain(dto.Decision))),
                EventKinds.VerificationRecorded => Read<VerificationRecordedV3>(json, dto =>
                    new VerificationRecorded(PayloadMapper.ToDomain(dto.Run))),
                EventKinds.GateOpened => Read<GateOpenedPayload>(json, dto =>
                    Opened(PayloadMapper.ToDomain(dto.Gate), schemaVersion)),
                EventKinds.GateDecided => Read<GateDecidedV1>(json, dto =>
                    new GateDecided(PayloadMapper.ToDomain(dto.Decision))),
                EventKinds.ReclassificationRecorded => Read<ReclassificationRecordedV2>(json, dto =>
                    new ReclassificationRecorded(PayloadMapper.ToDomain(dto.Reclassification), PayloadMapper.ToDomain(dto.Revision))),
                EventKinds.NoChangeReported => Read<NoChangeReportedV2>(json, dto =>
                    new NoChangeReported(PayloadMapper.ToDomain(dto.Disposition), PayloadMapper.ToDomain(dto.Revision))),
                EventKinds.ReviewRequested => Read<ReviewRequestedV1>(json, dto =>
                    new ReviewRequested(PayloadMapper.ToDomain(dto.Request))),
                EventKinds.ProofContractRecorded => Read<ProofContractRecordedV1>(json, dto =>
                    new ProofContractRecorded(PayloadMapper.ToDomain(dto.Contract))),
                EventKinds.ExecutionDelegated => Read<ExecutionDelegatedV1>(json, dto =>
                    new ExecutionDelegated(PayloadMapper.ToDomain(dto.Delegation))),
                EventKinds.ExecutionReturned => Read<ExecutionReturnedV1>(json, dto =>
                    new ExecutionReturned(PayloadMapper.ToDomain(dto.Handback))),
                EventKinds.ProofRecorded => Read<ProofRecordedV2>(json, dto =>
                    new ProofRecorded(PayloadMapper.ToDomain(dto.Proof))),
                EventKinds.ReviewRecorded => Read<ReviewRecordedV1>(json, dto =>
                    new ReviewRecorded(PayloadMapper.ToDomain(dto.Review))),
                _ => throw new EventStoreCorruptionException($"Unknown event kind '{kind}'.", taskId, sequence),
            };
        }
        catch (JsonException e)
        {
            throw new EventStoreCorruptionException($"Malformed '{kind}' payload: {e.Message}", taskId, sequence, e);
        }
        catch (FormatException e)
        {
            throw new EventStoreCorruptionException($"Invalid value in '{kind}' payload: {e.Message}", taskId, sequence, e);
        }
        catch (Core.InvalidProofException e)
        {
            // A stored contract or proof whose own shape Core refuses (a hash that does not match its content).
            throw new EventStoreCorruptionException($"Invalid value in '{kind}' payload: {e.Message}", taskId, sequence, e);
        }
        catch (Core.InvalidReviewException e)
        {
            // A stored review whose own shape Core refuses (a report that does not hash to the recorded hash).
            throw new EventStoreCorruptionException($"Invalid value in '{kind}' payload: {e.Message}", taskId, sequence, e);
        }
        catch (Core.InvalidGateException e)
        {
            // A stored gate or decision whose own shape Core refuses (a clarify gate bound to an implementation, an answer on a request for changes...).
            throw new EventStoreCorruptionException($"Invalid value in '{kind}' payload: {e.Message}", taskId, sequence, e);
        }
        catch (ArgumentException e)
        {
            // Core refused a stored identifier/text/id (invalid characters, blank, empty GUID...).
            throw new EventStoreCorruptionException($"Invalid value in '{kind}' payload: {e.Message}", taskId, sequence, e);
        }
    }

    private static EncodedPayload Write<T>(string kind, T dto)
        => Write(kind, VersionOf(kind), dto);

    private static EncodedPayload Write<T>(string kind, int version, T dto)
        => new(kind, version, JsonSerializer.Serialize(dto, Json));

    private static int[] ReadableVersions(string kind)
        => kind == EventKinds.GateOpened ? [GateOpenedPayloadVersion, HowGateOpenedPayloadVersion] : [VersionOf(kind)];

    /// <summary>The payload version of a <c>gate_opened</c> row, which is that of the gate it holds.</summary>
    private static int VersionOf(Gate gate)
        => gate.How is null ? GateOpenedPayloadVersion : HowGateOpenedPayloadVersion;

    /// <summary>A gate is read only at the version it is written at: neither version stands in for the other.</summary>
    private static GateOpened Opened(Gate gate, int schemaVersion)
        => schemaVersion == VersionOf(gate)
            ? new GateOpened(gate)
            : throw new FormatException($"A {gate.Type} gate is stored at payload version {VersionOf(gate)}, not {schemaVersion}.");

    /// <summary>The one payload version of a kind other than <c>gate_opened</c>: what is written, and all that is read.</summary>
    private static int VersionOf(string kind)
        => kind switch
        {
            EventKinds.TaskCreated => TaskCreatedPayloadVersion,
            EventKinds.VerificationRecorded => VerificationPayloadVersion,
            EventKinds.ImplementationRevisionRecorded or EventKinds.NoChangeReported => ImplementationPayloadVersion,
            EventKinds.ReclassificationRecorded => ReclassificationPayloadVersion,
            EventKinds.ProofRecorded => ProofPayloadVersion,
            _ => CurrentPayloadVersion,
        };

    // Decode dispatches on the kind, whose version has been checked (a gate's again once it is read), to the matching DTO type and mapping.
    private static DomainEvent Read<TDto>(string json, Func<TDto, DomainEvent> map)
        where TDto : class
    {
        var dto = JsonSerializer.Deserialize<TDto>(json, Json)
            ?? throw new JsonException("The payload is the JSON literal null.");

        return map(dto);
    }
}
