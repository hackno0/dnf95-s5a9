#pragma once
#include <cstdint>

struct DragonTransitionEntry {
    uint32_t monsterId;
    const wchar_t* applyAniW;
    const wchar_t* cancelAniW;
};

inline const DragonTransitionEntry kDragonTransitions[] = {
    { 9170000u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/swordman/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/swordman/transition_1.ani" }, // [0] job=0 p=1 swordman
    { 9170001u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/fighter/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/fighter/transition_1.ani" }, // [1] job=1 p=1 fighter
    { 9170002u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/gunner/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/gunner/transition_1.ani" }, // [2] job=2 p=1 gunner
    { 9170003u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/mage/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/mage/transition_1.ani" }, // [3] job=3 p=1 mage
    { 9170004u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/priest/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/priest/transition_1.ani" }, // [4] job=4 p=1 priest
    { 9170005u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_gunner/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_gunner/transition_1.ani" }, // [5] job=5 p=1 at_gunner
    { 9170006u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/thief/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/thief/transition_1.ani" }, // [6] job=6 p=1 thief
    { 9170007u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_fighter/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_fighter/transition_1.ani" }, // [7] job=7 p=1 at_fighter
    { 9170008u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_mage/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_mage/transition_1.ani" }, // [8] job=8 p=1 at_mage
    { 9170011u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_swordman/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/at_swordman/transition_1.ani" }, // [9] job=11 p=1 at_swordman
    { 9170012u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/knight/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/knight/transition_1.ani" }, // [10] job=12 p=1 knight
    { 9170013u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/demonic_lancer/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/demonic_lancer/transition_1.ani" }, // [11] job=13 p=1 demonic_lancer
    { 99990u, L"monster/goblin/cxx_artifact_national_summon_20261116/p1/sinsuatpriestcall_01.ani", L"monster/goblin/cxx_artifact_national_summon_20261116/p1/sinsuatpriestcall_01.ani" }, // [12] job=14 p=1 at_priest
    { 9170015u, L"monster/goblin/cxx_artifact_p1_alljobs_20261118/gun_blader/transition_0.ani", L"monster/goblin/cxx_artifact_p1_alljobs_20261118/gun_blader/transition_1.ani" }, // [13] job=15 p=1 gun_blader
    { 9170512u, L"monster/goblin/cxx_dragon234_20261125/p2/swordman/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/swordman/transition_cancel.ani" }, // [14] job=0 p=2 swordman_period2
    { 9170513u, L"monster/goblin/cxx_dragon234_20261125/p2/fighter/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/fighter/transition_cancel.ani" }, // [15] job=1 p=2 fighter_period2
    { 9170514u, L"monster/goblin/cxx_dragon234_20261125/p2/gunner/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/gunner/transition_cancel.ani" }, // [16] job=2 p=2 gunner_period2
    { 9170515u, L"monster/goblin/cxx_dragon234_20261125/p2/mage/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/mage/transition_cancel.ani" }, // [17] job=3 p=2 mage_period2
    { 9170516u, L"monster/goblin/cxx_dragon234_20261125/p2/priest/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/priest/transition_cancel.ani" }, // [18] job=4 p=2 priest_period2
    { 9170517u, L"monster/goblin/cxx_dragon234_20261125/p2/at_gunner/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/at_gunner/transition_cancel.ani" }, // [19] job=5 p=2 at_gunner_period2
    { 9170518u, L"monster/goblin/cxx_dragon234_20261125/p2/thief/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/thief/transition_cancel.ani" }, // [20] job=6 p=2 thief_period2
    { 9170519u, L"monster/goblin/cxx_dragon234_20261125/p2/at_fighter/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/at_fighter/transition_cancel.ani" }, // [21] job=7 p=2 at_fighter_period2
    { 9170520u, L"monster/goblin/cxx_dragon234_20261125/p2/at_mage/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/at_mage/transition_cancel.ani" }, // [22] job=8 p=2 at_mage_period2
    { 9170523u, L"monster/goblin/cxx_dragon234_20261125/p2/at_swordman/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/at_swordman/transition_cancel.ani" }, // [23] job=11 p=2 at_swordman_period2
    { 9170524u, L"monster/goblin/cxx_dragon234_20261125/p2/knight/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/knight/transition_cancel.ani" }, // [24] job=12 p=2 knight_period2
    { 9170525u, L"monster/goblin/cxx_dragon234_20261125/p2/demonic_lancer/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/demonic_lancer/transition_cancel.ani" }, // [25] job=13 p=2 demonic_lancer_period2
    { 9170526u, L"monster/goblin/cxx_dragon234_20261125/p2/at_priest/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/at_priest/transition_cancel.ani" }, // [26] job=14 p=2 at_priest_period2
    { 9170527u, L"monster/goblin/cxx_dragon234_20261125/p2/gun_blader/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p2/gun_blader/transition_cancel.ani" }, // [27] job=15 p=2 gun_blader_period2
    { 9170768u, L"monster/goblin/cxx_dragon234_20261125/p3/swordman/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/swordman/transition_cancel.ani" }, // [28] job=0 p=3 swordman_period3
    { 9170769u, L"monster/goblin/cxx_dragon234_20261125/p3/fighter/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/fighter/transition_cancel.ani" }, // [29] job=1 p=3 fighter_period3
    { 9170770u, L"monster/goblin/cxx_dragon234_20261125/p3/gunner/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/gunner/transition_cancel.ani" }, // [30] job=2 p=3 gunner_period3
    { 9170771u, L"monster/goblin/cxx_dragon234_20261125/p3/mage/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/mage/transition_cancel.ani" }, // [31] job=3 p=3 mage_period3
    { 9170772u, L"monster/goblin/cxx_dragon234_20261125/p3/priest/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/priest/transition_cancel.ani" }, // [32] job=4 p=3 priest_period3
    { 9170773u, L"monster/goblin/cxx_dragon234_20261125/p3/at_gunner/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/at_gunner/transition_cancel.ani" }, // [33] job=5 p=3 at_gunner_period3
    { 9170774u, L"monster/goblin/cxx_dragon234_20261125/p3/thief/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/thief/transition_cancel.ani" }, // [34] job=6 p=3 thief_period3
    { 9170775u, L"monster/goblin/cxx_dragon234_20261125/p3/at_fighter/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/at_fighter/transition_cancel.ani" }, // [35] job=7 p=3 at_fighter_period3
    { 9170776u, L"monster/goblin/cxx_dragon234_20261125/p3/at_mage/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/at_mage/transition_cancel.ani" }, // [36] job=8 p=3 at_mage_period3
    { 9170779u, L"monster/goblin/cxx_dragon234_20261125/p3/at_swordman/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/at_swordman/transition_cancel.ani" }, // [37] job=11 p=3 at_swordman_period3
    { 9170780u, L"monster/goblin/cxx_dragon234_20261125/p3/knight/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/knight/transition_cancel.ani" }, // [38] job=12 p=3 knight_period3
    { 9170781u, L"monster/goblin/cxx_dragon234_20261125/p3/demonic_lancer/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/demonic_lancer/transition_cancel.ani" }, // [39] job=13 p=3 demonic_lancer_period3
    { 9170782u, L"monster/goblin/cxx_dragon234_20261125/p3/at_priest/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/at_priest/transition_cancel.ani" }, // [40] job=14 p=3 at_priest_period3
    { 9170783u, L"monster/goblin/cxx_dragon234_20261125/p3/gun_blader/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p3/gun_blader/transition_cancel.ani" }, // [41] job=15 p=3 gun_blader_period3
    { 9171024u, L"monster/goblin/cxx_dragon234_20261125/p4/swordman/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/swordman/transition_cancel.ani" }, // [42] job=0 p=4 swordman_period4
    { 9171025u, L"monster/goblin/cxx_dragon234_20261125/p4/fighter/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/fighter/transition_cancel.ani" }, // [43] job=1 p=4 fighter_period4
    { 9171026u, L"monster/goblin/cxx_dragon234_20261125/p4/gunner/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/gunner/transition_cancel.ani" }, // [44] job=2 p=4 gunner_period4
    { 9171027u, L"monster/goblin/cxx_dragon234_20261125/p4/mage/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/mage/transition_cancel.ani" }, // [45] job=3 p=4 mage_period4
    { 9171028u, L"monster/goblin/cxx_dragon234_20261125/p4/priest/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/priest/transition_cancel.ani" }, // [46] job=4 p=4 priest_period4
    { 9171029u, L"monster/goblin/cxx_dragon234_20261125/p4/at_gunner/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/at_gunner/transition_cancel.ani" }, // [47] job=5 p=4 at_gunner_period4
    { 9171030u, L"monster/goblin/cxx_dragon234_20261125/p4/thief/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/thief/transition_cancel.ani" }, // [48] job=6 p=4 thief_period4
    { 9171031u, L"monster/goblin/cxx_dragon234_20261125/p4/at_fighter/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/at_fighter/transition_cancel.ani" }, // [49] job=7 p=4 at_fighter_period4
    { 9171032u, L"monster/goblin/cxx_dragon234_20261125/p4/at_mage/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/at_mage/transition_cancel.ani" }, // [50] job=8 p=4 at_mage_period4
    { 9171035u, L"monster/goblin/cxx_dragon234_20261125/p4/at_swordman/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/at_swordman/transition_cancel.ani" }, // [51] job=11 p=4 at_swordman_period4
    { 9171036u, L"monster/goblin/cxx_dragon234_20261125/p4/knight/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/knight/transition_cancel.ani" }, // [52] job=12 p=4 knight_period4
    { 9171037u, L"monster/goblin/cxx_dragon234_20261125/p4/demonic_lancer/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/demonic_lancer/transition_cancel.ani" }, // [53] job=13 p=4 demonic_lancer_period4
    { 9171038u, L"monster/goblin/cxx_dragon234_20261125/p4/at_priest/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/at_priest/transition_cancel.ani" }, // [54] job=14 p=4 at_priest_period4
    { 9171039u, L"monster/goblin/cxx_dragon234_20261125/p4/gun_blader/transition_apply.ani", L"monster/goblin/cxx_dragon234_20261125/p4/gun_blader/transition_cancel.ani" }, // [55] job=15 p=4 gun_blader_period4
};

inline const DragonTransitionEntry* FindDragonTransition(uint32_t monsterId) {
    for (const auto& e : kDragonTransitions) {
        if (e.monsterId == monsterId) return &e;
    }
    return nullptr;
}
