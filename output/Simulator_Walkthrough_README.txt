SIMULATOR WALKTHROUGH / ???????

Research project: correction timing and response feedback for an embodied virtual assistant.
Run date: 9 November 2026 (Europe/London).
Runtime verified: Meta XR Simulator v207.1, Unity 6000.3.8f1.
Control: local Unity MCP stdio server (initialize -> tools/list -> tools/call).

Actual task: move the yellow duck to box 3.
Planned first-action error: box 4.
Injected correction text: No, box 3.

A / PostHoc: completed the wrong placement; accepted correction afterwards; repeated the task to box 3; result confirmed.
B / DuringNoFeedback: trigger did not pause the drone; correction changed its destination to box 3 while execution continued; task completed.
C / DuringWithFeedback: trigger paused the drone and turned it towards the simulated user; the actual listening cue was displayed; correction changed its destination to box 3 and execution resumed; task completed.

IMPORTANT SCOPE
These are real captures of the running Unity prototype under Meta XR Simulator.
The walkthrough used scripted text and resolved-target injection, bypassing microphone transcription and VLM grounding. It verifies task/correction logic and simulated action, not speech/vision accuracy, real-headset reliability, or participant experience.
The camera pose was adjusted temporarily to make the screenshots readable. The current scene is a virtual room, with passthrough disabled.
The same toy Transform reference was used across the successful condition runs. Several scene objects share the display name Duck.
B and C were repeated for photography; these are demonstration sessions, not experimental observations or comparable timing results.

????
03_room_overview.png: virtual room and simulated hands / ???????
02_A_introduction.png: introduction to correction after completion / A ?????
06_A_wrong_box_close.png: completed wrong placement, awaiting review / ???4????????
07_A_corrected_box3.png: corrected placement in box 3 / ?????3???
10_B_listening.png: B continues while the correction is given / B ?????????
11_B_corrected_destination.png: B after redirection / B ???????
10_C_listening.png: C stopped and facing the user, with listening cue / C ???????????????
11_C_corrected_destination.png: C resumes toward corrected destination / C ?????
12_C_completed.png: completion panel / ?????

Research gap and primary-paper references are in the two PDFs (page 2 and appendix).
??gap??????????PDF?2?????????

RESTORATION
Play mode was stopped after capture. The simulator override was deactivated. The source scene remains unchanged and clean; participant P01 and five trials per condition were restored by leaving Play mode. Demonstration CSV files are isolated under StudyLogs/MeetingDemo and are not participant data.
