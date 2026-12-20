#!/usr/bin/env bash
# Prints the `dotnet test --filter` expression for one shard of
# BackendConfiguration.Pn.Integration.Test.
#
# Usage: integration-test-filter.sh <shard>     (1 .. number of groups + 1)
#        integration-test-filter.sh --count     (prints the number of shards)
#
# Every test runs in exactly one shard, including test classes added later:
#   * SHARD_GROUPS is an ordered list. Shard k runs the tests that match a pattern of
#     group k AND no pattern of any earlier group, so the first matching group
#     wins and no test can run twice.
#   * The last shard is the catch-all: it runs every test that matches NO
#     pattern of ANY group. A new class whose name fits no group lands there;
#     it can never be silently skipped.
#
# Patterns are FullyQualifiedName substrings anchored on the namespace
# ("Pn.Integration.Test.<ClassPrefix>"), so they match class-name prefixes and
# cannot accidentally match a method name.
#
# ControlSets. (the Compliance control-set classes, namespace ControlSets) has
# its own shard: in the catch-all it pushed that shard past the job timeout.
#
# Balanced on CI run 45569189220 (slowest shard ~474 s, bound by
# BackendConfigurationAssignmentWorkerServiceHelperTest alone). Rebalance by
# moving prefixes between groups; correctness does not depend on it.
set -euo pipefail

NS='Pn.Integration.Test.'

SHARD_GROUPS=(
  "AdhocRestEndpointMatrix"
  "AdhocGrpcEndpointMatrix"
  "BackendConfigurationAssignmentWorker Compliance Adhoc Live Inbox"
  "Calendar TailBite."
  "BackendConfiguration Event Worker"
  "ControlSets."
)

shards=$(( ${#SHARD_GROUPS[@]} + 1 ))

if [[ "${1:-}" == "--count" ]]; then
  echo "$shards"
  exit 0
fi

shard="${1:?usage: $0 <shard 1..$shards> | --count}"
if ! [[ "$shard" =~ ^[0-9]+$ ]] || (( shard < 1 || shard > shards )); then
  echo "shard must be 1..$shards, got '$shard'" >&2
  exit 1
fi

# NOT-contains clauses for every pattern of groups 1 .. $1.
exclude_groups_up_to() {
  local upto=$1 out="" g p
  for (( g = 0; g < upto; g++ )); do
    for p in ${SHARD_GROUPS[$g]}; do
      out+="&FullyQualifiedName!~${NS}${p}"
    done
  done
  printf '%s' "$out"
}

if (( shard == shards )); then
  # Catch-all: matches no pattern of any group.
  filter=$(exclude_groups_up_to "${#SHARD_GROUPS[@]}")
  filter=${filter#&}
else
  idx=$(( shard - 1 ))
  include=""
  for p in ${SHARD_GROUPS[$idx]}; do
    include+="|FullyQualifiedName~${NS}${p}"
  done
  filter="(${include#|})$(exclude_groups_up_to "$idx")"
fi

printf '%s\n' "$filter"
