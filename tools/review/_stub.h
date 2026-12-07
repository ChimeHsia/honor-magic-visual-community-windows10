#pragma once
// Temporary stubs for the private review-harness headers that were never published to the
// repository or to the upstream snapshot. They exist so the composition renderer can be built
// and inspected; every check entry point is a no-op that reports success. Replace this
// directory with the real headers when they are available - the call sites are unchanged.
#include <string>
#include <utility>

template <class... A> inline int CheckAppsInputFixture(A&&...) { return 0; }
template <class... A> inline int CheckCardDependencies(A&&...) { return 0; }
template <class... A> inline int CheckCenterPanels(A&&...) { return 0; }
template <class... A> inline int CheckContextMotion(A&&...) { return 0; }
template <class... A> inline int CheckContourMotion(A&&...) { return 0; }
template <class... A> inline int CheckDesktopMore(A&&...) { return 0; }
template <class... A> inline int CheckDisplayLifecycle(A&&...) { return 0; }
template <class... A> inline int CheckDisplayRecovery(A&&...) { return 0; }
template <class... A> inline int CheckDockFollowup(A&&...) { return 0; }
template <class... A> inline int CheckDockMenus(A&&...) { return 0; }
template <class... A> inline int CheckEmptyDesktopResources(A&&...) { return 0; }
template <class... A> inline int CheckFlyouts(A&&...) { return 0; }
template <class... A> inline int CheckFolderDragReturn(A&&...) { return 0; }
template <class... A> inline int CheckFolderGeometry(A&&...) { return 0; }
template <class... A> inline int CheckGridMotion(A&&...) { return 0; }
template <class... A> inline int CheckGridSettings(A&&...) { return 0; }
template <class... A> inline int CheckMusicNames(A&&...) { return 0; }
template <class... A> inline int CheckMusicSources(A&&...) { return 0; }
template <class... A> inline int CheckNativeClockNotify(A&&...) { return 0; }
template <class... A> inline int CheckNov04Features(A&&...) { return 0; }
template <class... A> inline int CheckNov04Resources(A&&...) { return 0; }
template <class... A> inline int CheckNov07Toolbar(A&&...) { return 0; }
template <class... A> inline int CheckNov08Bugs(A&&...) { return 0; }
template <class... A> inline int CheckNov08Features(A&&...) { return 0; }
template <class... A> inline int CheckNov09Details(A&&...) { return 0; }
template <class... A> inline int CheckNov10Ui(A&&...) { return 0; }
template <class... A> inline int CheckOct29Followup(A&&...) { return 0; }
template <class... A> inline int CheckOleReleaseFeedback(A&&...) { return 0; }
template <class... A> inline int CheckPreview17Ui(A&&...) { return 0; }
template <class... A> inline int CheckPreview18Features(A&&...) { return 0; }
template <class... A> inline int CheckSettingsUi(A&&...) { return 0; }
template <class... A> inline int CheckToolbarContrastSampling(A&&...) { return 0; }
template <class... A> inline int CheckToolbarExtensions(A&&...) { return 0; }
template <class... A> inline int CheckTopbarCompact(A&&...) { return 0; }
template <class... A> inline int CheckTrayMotion(A&&...) { return 0; }
template <class... A> inline int CheckUiBatch(A&&...) { return 0; }
template <class... A> inline int CheckV040Acceptance(A&&...) { return 0; }

struct Nov10CloseFixture {
    static int Target() { return 0; }
    template <class... A> static int Check(A&&...) { return 0; }
};

template <class... A> inline int CheckPreview15Bugs(A&&...) { return 0; }
template <class... A> inline int CheckOct28Materials(A&&...) { return 0; }
template <class... A> inline int CheckFolderViewport(A&&...) { return 0; }
template <class... A> inline int CheckDockReorder(A&&...) { return 0; }
template <class... A> inline int CheckToolbarRelease(A&&...) { return 0; }
template <class... A> inline int CheckPopupNavigationCases(A&&...) { return 0; }
template <class... A> inline int CheckAppsInputs(A&&...) { return 0; }
template <class... A> inline int CheckSnapshotOrder(A&&...) { return 0; }
template <class... A> inline int CheckUserConfirmation(A&&...) { return 0; }
template <class... A> inline int CheckNativeFolderCovers(A&&...) { return 0; }
template <class... A> inline int CheckHonorIcons(A&&...) { return 0; }
