"""Offline decision fixtures for TASK-026 and TASK-053."""

from collections import Counter
from dataclasses import dataclass

NEVER = float("inf")
ROLES = ("military", "industry", "logistics")


@dataclass(frozen=True)
class Occupancy:
    resource: str
    start: int
    end: int


@dataclass(frozen=True)
class Draw:
    pool: str
    at: int
    amount: int


def fits(occupancies, draws, committed_trips=(), committed_draws=(), stock=(), receipts=()):
    by_resource = {}
    for claim in (*committed_trips, *occupancies):
        by_resource.setdefault(claim.resource, []).append((claim.start, claim.end))

    for intervals in by_resource.values():
        intervals.sort()
        if any(next_start < end for (_, end), (next_start, _) in zip(intervals, intervals[1:])):
            return False

    balance = Counter(dict(stock))
    # Events at the same time use committed receipts before draws.
    changes = {}
    for receipt in receipts:
        changes.setdefault(receipt.at, Counter())[receipt.pool] += receipt.amount
    for draw in (*committed_draws, *draws):
        changes.setdefault(draw.at, Counter())[draw.pool] -= draw.amount
    for at in sorted(changes):
        balance.update(changes[at])
        if any(amount < 0 for amount in balance.values()):
            return False
    return True


@dataclass(frozen=True)
class Proposal:
    key: str
    tiers: tuple
    role_effects: tuple
    feasible: bool = True
    lawful: bool = True


def charter_key(option):
    return tuple(
        field
        for deadlines in option.tiers
        for field in (-len(deadlines), min(deadlines, default=NEVER))
    ) + (option.key,)


def role_key(option, role):
    rank, primary, supporting, readiness = option.role_effects[ROLES.index(role)]
    return (-rank, -primary, -supporting, readiness, charter_key(option))


def council(options, style, present=ROLES, chair=None):
    options = [option for option in options if option.feasible and option.lawful]
    if not options:
        return None
    if style == "chair" and chair in present:
        return min(options, key=lambda option: role_key(option, chair)).key
    if style == "majority":
        votes = Counter(
            min(options, key=lambda option: role_key(option, role)).key
            for role in present
        )
        for key, votes_for_option in votes.items():
            if votes_for_option >= 2:
                return key
    return min(options, key=charter_key).key


def may_revise(style, used, material, material_roles, named_change, time_to_act):
    if used or not named_change or not time_to_act:
        return False
    if material:
        return True
    if style == "chair":
        return material_roles >= 1
    if style == "majority":
        return material_roles >= 2
    return False


def bounded_search(candidates, candidate_limit=64, check_limit=256):
    examined = checks = 0
    verified = []
    for candidate, required_checks, feasible in candidates:
        if examined == candidate_limit or checks + required_checks > check_limit:
            return "incomplete", tuple(verified), examined, checks
        examined += 1
        checks += required_checks
        if feasible:
            verified.append(candidate)
    return "exhausted", tuple(verified), examined, checks


def next_disposition(material_change, competition, pending_choice, feasible, can_recover):
    if not feasible:
        return "blocked" if can_recover else "unfulfilled"
    if not competition:
        return "owner-validation"
    if material_change and pending_choice:
        return "council"
    return "keep-decision"


@dataclass(frozen=True)
class Dispute:
    identity: str
    revision_used: bool = False


def consume_shared_revision(disputes):
    if any(dispute.revision_used for dispute in disputes):
        return tuple(disputes), False
    return tuple(Dispute(dispute.identity, True) for dispute in disputes), True


def assess_at_boundary(events, watched):
    return sorted({(at, watched[fact]) for at, fact in events if fact in watched})


def assess_delivery(deadline, earliest_still_possible, review_by, now):
    if (deadline is not None and earliest_still_possible is not None
            and earliest_still_possible > deadline):
        return "unfulfilled"
    if review_by is not None and now >= review_by:
        return "review"
    return "open"


def admit_groups(groups, owners, approved):
    """Owners supply a pure check against one decision boundary."""
    admitted = set()
    for key, required in groups.items():
        if key in approved and all(owners[owner] for owner in required):
            admitted.add(key)
    return admitted


def can_release(authorized, owner_allows, safe_boundary):
    return authorized and owner_allows and safe_boundary


@dataclass(frozen=True)
class Candidate:
    key: str
    band: int
    benefit: int
    cost: int
    resource: str
    eligible: bool = True


def shortlist(candidates, limit):
    allowed = (
        option for option in candidates
        if option.eligible and (option.band < 2 or option.benefit > option.cost)
    )
    ordered = sorted(allowed, key=lambda option: (
        option.band, -(option.benefit - option.cost), option.key
    ))
    return ordered[:limit]


def commit_wave(choices, freight_ships=(), rejected=(), capacity=()):
    result = {}
    remaining = Counter(dict(capacity))
    for ship, options in sorted(choices.items()):
        if ship in freight_ships:
            continue
        for option in options:
            if (ship, option.key) not in rejected and remaining[option.resource] > 0:
                remaining[option.resource] -= 1
                result[ship] = option.key
                break
    return result


def can_issue(active_controller, observed, current, authorized):
    return active_controller and observed == current and authorized


def goal_key(goal):
    tier, priority, deadline, identity = goal
    return tier, -priority, deadline if deadline is not None else NEVER, identity


@dataclass(frozen=True)
class Request:
    identity: str
    revision: int
    need: str
    quantity: int
    deadline: int | None
    review_by: int | None
    predecessor: str | None = None


def update_request(current, action, **changes):
    values = dict(changes)
    if action == "renew":
        if set(values) != {"review_by"}:
            raise ValueError("renewal can change only the review time")
    elif action == "revise":
        if not set(values) <= {"quantity", "deadline", "review_by"}:
            raise ValueError("revision retains request identity and need")
    elif action == "replace":
        if values.get("identity", current.identity) == current.identity:
            raise ValueError("replacement requires a new identity")
        if values.get("need", current.need) == current.need:
            raise ValueError("same need retains its identity")
        return Request(revision=1, predecessor=current.identity, **values)
    else:
        raise ValueError(action)
    fields = {
        "identity": current.identity,
        "revision": current.revision + 1,
        "need": current.need,
        "quantity": current.quantity,
        "deadline": current.deadline,
        "review_by": current.review_by,
        "predecessor": current.predecessor,
    }
    return Request(**(fields | values))


def request_matches(request, reference):
    return (request.identity, request.revision) == reference


@dataclass(frozen=True)
class SearchCursor:
    revision: int
    offset: int


def probe_options(candidates, revision, cursor=None, cheap_limit=32, expensive_limit=4):
    ordered = sorted(candidates, key=lambda entry: (entry[0], entry[1]))
    start = cursor.offset if cursor is not None and cursor.revision == revision else 0
    if start >= len(ordered):
        return None, (), None
    band = ordered[start][0]
    called = []
    eligible = []
    stop = min(len(ordered), start + cheap_limit)
    next_index = stop
    for index in range(start, stop):
        current_band, option, requires_probe, feasible = ordered[index]
        if current_band != band or (requires_probe and len(called) == expensive_limit):
            next_index = index
            break
        if requires_probe:
            called.append(option)
        if feasible:
            eligible.append(option)
    if eligible:
        return min(eligible), tuple(called), None
    continuation = SearchCursor(revision, next_index) if next_index < len(ordered) else None
    return None, tuple(called), continuation


def goal_wave(pending, limit=16):
    ordered = sorted(pending, key=lambda item: (item[1][0], item[0], goal_key(item[1])))
    return ordered[:limit], ordered[limit:]
