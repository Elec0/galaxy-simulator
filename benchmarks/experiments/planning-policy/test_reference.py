from concurrent.futures import ThreadPoolExecutor
from dataclasses import asdict
from itertools import permutations, product
import json
import unittest

from reference import (
    Candidate,
    Dispute,
    Draw,
    Occupancy,
    Proposal,
    Request,
    SearchCursor,
    admit_groups,
    assess_at_boundary,
    assess_delivery,
    bounded_search,
    can_issue,
    can_release,
    commit_wave,
    consume_shared_revision,
    council,
    fits,
    goal_key,
    goal_wave,
    may_revise,
    next_disposition,
    probe_options,
    request_matches,
    shortlist,
    update_request,
)


def proposal(key, tiers=((), (), ()), effects=(0, 0, 0), **constraints):
    return Proposal(key, tiers, tuple((value, 0, 0, 0) for value in effects), **constraints)


class Claims(unittest.TestCase):
    def test_full_patrol_and_shipyard_conflict_even_though_each_fits(self):
        patrol = Occupancy("freighter", 0, 5)
        yard = Occupancy("freighter", 3, 5)
        self.assertTrue(fits([patrol], []))
        self.assertTrue(fits([yard], []))
        self.assertFalse(fits([patrol, yard], []))
        self.assertFalse(fits([yard], [], committed_trips=[patrol]))

    def test_shortened_patrol_and_exact_handoff(self):
        patrol = Occupancy("freighter", 0, 4)
        yard = Occupancy("freighter", 4, 6)
        self.assertTrue(fits([yard, patrol], []))

    def test_second_freighter_does_not_conflict(self):
        self.assertTrue(fits([Occupancy("first", 0, 5), Occupancy("second", 3, 5)], []))

    def test_stock_replenishment_and_authorized_substitution(self):
        station = (("regulators", 8), ("other", 3))
        defense = Draw("regulators", 2, 6)
        default = Draw("regulators", 3, 5)
        alternate = [Draw("regulators", 3, 2), Draw("other", 3, 3)]
        self.assertTrue(fits([], [defense], stock=station))
        self.assertTrue(fits([], [default], stock=station))
        self.assertFalse(fits([], [defense, default], stock=station, receipts=[Draw("regulators", 5, 3)]))
        self.assertFalse(fits([], [default], stock=station, committed_draws=[defense]))
        self.assertTrue(fits([], [defense, default], stock=station, receipts=[Draw("regulators", 3, 3)]))
        self.assertTrue(fits([], [defense, *alternate], stock=station))
        self.assertFalse(fits([], [defense, *alternate], stock=(("regulators", 8), ("other", 2))))

    def test_pairwise_stock_check_misses_three_way_contention(self):
        draws = [Draw("regulators", hour, 3) for hour in (1, 2, 3)]
        for first, second in permutations(draws, 2):
            self.assertTrue(fits([], [first, second], stock=(("regulators", 8),)))
        self.assertFalse(fits([], draws, stock=(("regulators", 8),)))

    def test_exhaustive_draws_against_prefix_balance(self):
        for stock, left, right, receipt, receipt_at in product(range(6), repeat=5):
            spends = (Draw("p", 1, left), Draw("p", 3, right))
            expected = all(
                stock + (receipt if receipt_at <= time else 0)
                >= sum(draw.amount for draw in spends if draw.at <= time)
                for time in (1, 3)
            )
            actual = fits([], spends, stock=(("p", stock),), receipts=[Draw("p", receipt_at, receipt)])
            self.assertEqual(expected, actual, (stock, left, right, receipt, receipt_at))

    def test_exhaustive_occupancy_against_tick_intersection(self):
        intervals = [(start, end) for start in range(5) for end in range(start + 1, 6)]
        for (start_a, end_a), (start_b, end_b) in product(intervals, repeat=2):
            expected = set(range(start_a, end_a)).isdisjoint(range(start_b, end_b))
            self.assertEqual(expected, fits([Occupancy("ship", start_a, end_a),
                                             Occupancy("ship", start_b, end_b)], []))


class CombinedSchedules(unittest.TestCase):
    def test_freighter_conflict_to_reopen_to_combined_admission(self):
        original_patrol = Occupancy("freighter", 0, 5)
        shipyard = Occupancy("freighter", 4, 6)
        self.assertFalse(fits([original_patrol, shipyard], []))
        self.assertEqual("council", next_disposition(True, True, True, True, True))
        chosen = council([
            proposal("patrol", ((), (), (4,))),
            proposal("yard", ((), (6,), ())),
        ], "charter")
        self.assertEqual("yard", chosen)
        self.assertTrue(may_revise("charter", False, True, 0, True, True))
        shortened = Occupancy("freighter", 0, 4)
        self.assertTrue(fits([shortened, shipyard], []))
        self.assertEqual("owner-validation", next_disposition(True, False, True, True, True))
        self.assertEqual({"trips"}, admit_groups(
            {"trips": ("transport", "yard")}, {"transport": True, "yard": True}, {"trips"}))

    def test_same_ship_and_stock_proposal_can_fail_if_one_owner_cannot_admit(self):
        delivery = Occupancy("freighter", 1, 3)
        draw = Draw("regulators", 1, 5)
        self.assertTrue(fits([delivery], [draw], stock=(("regulators", 8),)))
        self.assertFalse(fits([delivery], [draw], stock=(("regulators", 8),),
                              committed_draws=[Draw("regulators", 0, 6)]))
        self.assertEqual(set(), admit_groups(
            {"dispatch": ("transport", "inventory")},
            {"transport": True, "inventory": False}, {"dispatch"}))


class Government(unittest.TestCase):
    def setUp(self):
        self.patrol = proposal("patrol", ((), (), (4,)), (5, 0, 5))
        self.yard = proposal("yard", ((), (6,), ()), (0, 5, 0))
        self.depot = proposal("depot", ((), (), (9,)), (0, 0, 6))

    def test_styles_can_choose_differently_from_same_feasible_options(self):
        options = (self.patrol, self.yard)
        self.assertEqual("yard", council(options, "charter"))
        self.assertEqual("patrol", council(options, "chair", chair="military"))
        self.assertEqual("patrol", council(options, "majority"))

    def test_split_vote_vacancy_and_missing_voters_fall_back(self):
        options = (self.patrol, self.yard, self.depot)
        self.assertEqual("yard", council(options, "majority"))
        self.assertEqual("yard", council(options, "chair", chair="military", present=("industry",)))
        self.assertEqual("yard", council(options, "majority", present=("military",)))

    def test_essential_defense_and_hard_limits(self):
        defense = proposal("defense", ((2,), (), ()), (5, 0, 0))
        controller = proposal("controller", ((), (3,), ()), (0, 5, 5))
        illicit = proposal("illicit", ((1,), (3,), ()), (10, 10, 10), lawful=False)
        unavailable = proposal("unavailable", ((1,), (3,), ()), (11, 11, 11), feasible=False)
        options = [defense, controller, illicit, unavailable]
        self.assertEqual("defense", council(options, "charter"))
        self.assertEqual("controller", council(options, "majority"))
        self.assertIsNone(council([illicit, unavailable], "charter"))

    def test_charter_outcomes_deadlines_and_ties_are_order_invariant(self):
        first = proposal("a", ((3,), (), ()))
        later = proposal("b", ((4,), (), ()))
        tie = proposal("z", ((3,), (), ()))
        many = proposal("two", ((5, 6), (), ()))
        for options in permutations((first, later, tie)):
            self.assertEqual("a", council(options, "charter"))
        self.assertEqual("two", council([first, many], "charter"))

    def test_revision_requires_materiality_named_change_time_and_allowance(self):
        for used, named, time in product((False, True), repeat=3):
            self.assertEqual(not used and named and time,
                             may_revise("charter", used, True, 0, named, time))
        self.assertFalse(may_revise("charter", False, False, 2, True, True))
        self.assertTrue(may_revise("chair", False, False, 1, True, True))
        self.assertFalse(may_revise("majority", False, False, 1, True, True))
        self.assertTrue(may_revise("majority", False, False, 2, True, True))

    def test_work_caps_distinguish_bounded_incomplete_and_exhausted(self):
        late = [(index, 4, index == 64) for index in range(65)]
        self.assertEqual(("incomplete", (), 64, 256), bounded_search(late))
        self.assertEqual(("exhausted", (), 64, 256), bounded_search(late[:-1]))
        self.assertEqual(("exhausted", (63,), 64, 256), bounded_search([*late[:63], (63, 4, True)]))
        self.assertEqual(("incomplete", (), 1, 255),
                         bounded_search([(0, 255, False), (1, 2, True)]))
        self.assertEqual(("incomplete", (0, 2), 3, 9),
                         bounded_search([(0, 3, True), (1, 3, False), (2, 3, True),
                                         (3, 3, True)], check_limit=10))


class Lifecycle(unittest.TestCase):
    def test_renew_revise_and_replace_preserve_distinct_identities(self):
        original = Request("patrol", 1, "patrol refit", 8, 6, 4)
        renewed = update_request(original, "renew", review_by=5)
        self.assertEqual(("patrol", 2, 8, 6, 5),
                         (renewed.identity, renewed.revision, renewed.quantity,
                          renewed.deadline, renewed.review_by))
        with self.assertRaises(ValueError):
            update_request(original, "renew", deadline=10)
        revised = update_request(renewed, "revise", quantity=4)
        self.assertTrue(request_matches(revised, ("patrol", 3)))
        self.assertFalse(request_matches(revised, ("patrol", 2)))
        replacement = update_request(revised, "replace", identity="depot", need="depot repair",
                                     quantity=3, deadline=None, review_by=7)
        self.assertEqual(("depot", 1, "patrol"),
                         (replacement.identity, replacement.revision, replacement.predecessor))
        self.assertFalse(request_matches(replacement, ("patrol", 3)))


    def test_merge_and_split_share_used_revision(self):
        freight = Dispute("freight")
        stock = Dispute("stock")
        revised, authorized = consume_shared_revision([freight, stock])
        self.assertTrue(authorized)
        self.assertEqual(["freight", "stock"], [item.identity for item in revised])
        for split in revised:
            self.assertFalse(consume_shared_revision([split])[1])
        self.assertTrue(consume_shared_revision([Dispute("later-rotation")])[1])

    def test_previously_spent_round_blocks_combined_revision(self):
        previous = Dispute("freight", True)
        joined = Dispute("stock")
        resulting, authorized = consume_shared_revision([previous, joined])
        self.assertFalse(authorized)
        self.assertEqual((previous, joined), resulting)

    def test_wake_is_not_necessarily_council_escalation(self):
        self.assertEqual("council", next_disposition(True, True, True, True, True))
        self.assertEqual("owner-validation", next_disposition(True, False, True, True, True))
        self.assertEqual("keep-decision", next_disposition(False, True, True, True, True))
        self.assertEqual("keep-decision", next_disposition(True, True, False, True, True))
        self.assertEqual("blocked", next_disposition(True, False, True, False, True))
        self.assertEqual("unfulfilled", next_disposition(True, False, True, False, False))

    def test_hard_cutoff_checks_recovery_and_includes_boundary(self):
        self.assertEqual("open", assess_delivery(6, 6, None, 4))
        self.assertEqual("unfulfilled", assess_delivery(6, 7, None, 4))
        self.assertEqual("open", assess_delivery(6, None, None, 4))
        self.assertEqual("review", assess_delivery(None, 10, 8, 8))
        self.assertEqual("open", assess_delivery(None, 10, 8, 7))

    def test_events_coalesce_after_commit_and_ignore_unwatched_facts(self):
        watched = {"route-open": "request-1", "stock-change": "request-1",
                   "ship-free": "request-2"}
        events = [(4, "route-open"), (4, "stock-change"), (4, "ship-free"),
                  (4, "graphics-ready"), (5, "ship-free")]
        expected = [(4, "request-1"), (4, "request-2"), (5, "request-2")]
        for permutation in permutations(events):
            self.assertEqual(expected, assess_at_boundary(permutation, watched))

    def test_multi_owner_group_fails_closed_and_only_approved_independent_work_proceeds(self):
        groups = {"dependent": ("inventory", "yard"), "independent": ("freight",)}
        owners = {"inventory": True, "yard": False, "freight": True}
        self.assertEqual(set(), admit_groups(groups, owners, {"dependent"}))
        self.assertEqual({"independent"}, admit_groups(groups, owners, groups))
        owners["yard"] = True
        self.assertEqual(set(groups), admit_groups(groups, owners, groups))

    def test_preemption_requires_authority_owner_and_safe_boundary(self):
        for decision in product((False, True), repeat=3):
            self.assertEqual(all(decision), can_release(*decision))

    def test_goals_rank_by_tier_priority_deadline_and_id(self):
        goals = [(2, 99, 0, "expand"), (0, 1, None, "defend"),
                 (1, 2, 4, "build-b"), (1, 2, 4, "build-a"), (1, 2, None, "build-c"),
                 (1, 3, None, "contract")]
        self.assertEqual(["defend", "contract", "build-a", "build-b", "build-c", "expand"],
                         [goal[-1] for goal in sorted(goals, key=goal_key)])

    def test_goal_wave_bounds_work_and_retains_original_queue_rank(self):
        same_boundary = [(5, (2, 1, None, f"goal-{item:02}")) for item in range(20)]
        batch, pending = goal_wave(reversed(same_boundary))
        self.assertEqual(16, len(batch))
        self.assertEqual(same_boundary[16:], pending)
        urgent = (6, (0, 10, 7, "new-urgent"))
        discretionary = (6, (2, 10, None, "new-discretionary"))
        next_batch, remainder = goal_wave([urgent, discretionary, *pending])
        self.assertEqual([urgent, *pending, discretionary], next_batch)
        self.assertEqual([], remainder)


class ShipSelection(unittest.TestCase):
    def setUp(self):
        self.haul = Candidate("haul", 2, 8, 3, "freight")
        self.mine = Candidate("mine", 2, 5, 2, "ore")
        self.repair = Candidate("repair", 0, 0, 4, "repair")
        self.patrol = Candidate("patrol", 1, 0, 3, "patrol")

    def test_safety_and_assignment_precede_optional_work(self):
        self.assertEqual(["repair", "patrol", "haul", "mine"],
                         [x.key for x in shortlist([self.mine, self.haul, self.patrol, self.repair], 4)])

    def test_wait_on_nonpositive_work_and_filter_ineligible_access(self):
        zero = Candidate("balanced", 2, 2, 2, "ore")
        unreachable = Candidate("unreachable", 1, 100, 0, "station", False)
        self.assertEqual([], shortlist([zero, unreachable], 4))

    def test_loser_uses_bounded_fallback_after_owner_rejection(self):
        paths = {2: shortlist([self.haul, self.mine], 2), 1: [self.haul]}
        capacity = (("freight", 1), ("ore", 1))
        self.assertEqual({1: "haul", 2: "mine"}, commit_wave(paths, capacity=capacity))
        self.assertEqual({2: "mine"}, commit_wave(paths, rejected={(1, "haul"), (2, "haul")},
                                                  capacity=capacity))
        self.assertEqual({1: "haul"}, commit_wave({1: [self.haul], 2: paths[2][:1]}, capacity=capacity))

    def test_cheap_and_expensive_evaluation_caps(self):
        cheap = [(1, index, False, index == 32) for index in range(33)]
        expensive = [(1, index, True, index == 4) for index in range(5)]
        self.assertEqual((None, (), SearchCursor(1, 32)), probe_options(cheap, 1))
        self.assertEqual((None, (0, 1, 2, 3), SearchCursor(1, 4)), probe_options(expensive, 1))
        expensive[3] = (1, 3, True, True)
        self.assertEqual((3, (0, 1, 2, 3), None), probe_options(reversed(expensive), 1))

    def test_saved_cursor_resumes_unprocessed_candidate_before_optional(self):
        candidates = [(1, index, True, index == 4) for index in range(5)]
        candidates.append((2, 0, True, True))
        choice, _, cursor = probe_options(candidates, revision=3)
        self.assertIsNone(choice)
        saved_cursor = SearchCursor(**json.loads(json.dumps(asdict(cursor))))
        self.assertEqual((4, (4,), None), probe_options(candidates, 3, saved_cursor))
        inserted_safety = [(0, 9, True, True), *candidates]
        self.assertEqual((9, (9,), None), probe_options(inserted_safety, 4, saved_cursor))

    def test_wait_facts_restore_and_replay_on_relevant_change(self):
        saved = json.dumps({"watched": {"access-granted": "ship-9"}, "since": 20})
        restored = json.loads(saved)
        events = [(21, "other-ship-idle"), (23, "access-granted"), (23, "access-granted")]
        self.assertEqual([(23, "ship-9")], assess_at_boundary(events, restored["watched"]))

    def test_freight_wave_precedes_ordinary_assessment(self):
        paths = {1: shortlist([self.haul, self.mine], 2), 2: [self.mine]}
        self.assertEqual({2: "mine"}, commit_wave(paths, freight_ships={1}, capacity=(("ore", 1),)))

    def test_faction_affiliation_and_stale_direction_do_not_grant_control(self):
        current = (7, 2)
        self.assertFalse(can_issue(False, current, current, True))
        self.assertFalse(can_issue(True, (7, 1), current, True))
        self.assertFalse(can_issue(True, (6, 2), current, True))
        self.assertFalse(can_issue(True, current, current, False))
        self.assertTrue(can_issue(True, current, current, True))

    def test_serialized_inputs_and_partitioned_evaluation_commit_identically(self):
        snapshot = {ship: [asdict(x) for x in (self.haul, self.mine)] for ship in range(1, 33)}
        restored = json.loads(json.dumps(snapshot))
        items = [(int(ship), list(reversed(choices))) for ship, choices in restored.items()]
        items.reverse()

        def evaluate(item):
            ship, choices = item
            return ship, shortlist([Candidate(**choice) for choice in choices], 2)

        capacity = (("freight", 4), ("ore", 3))
        expected = {ship: "haul" if ship <= 4 else "mine" for ship in range(1, 8)}
        self.assertEqual(expected, commit_wave(dict(map(evaluate, snapshot.items())), capacity=capacity))
        for workers in (1, 2, 4, 8):
            with ThreadPoolExecutor(max_workers=workers) as executor:
                complete = list(executor.map(evaluate, items))
            for result_order in (complete, list(reversed(complete)), complete[::2] + complete[1::2]):
                self.assertEqual(expected, commit_wave(dict(result_order), capacity=capacity))


if __name__ == "__main__":
    unittest.main()
