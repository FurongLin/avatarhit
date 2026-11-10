using System;
using UnityEngine;

// What the user study's panels say, and how long new buttons wait before they can be pressed. Sits on its own object in
// the scene (Study UI Settings); UserStudy reads it whenever a panel shows, so changes in Play mode show on the next
// panel (and are lost when Play mode ends, as always).
[DisallowMultipleComponent]
public class StudyUISettings : MonoBehaviour
{
    // Everything the panels say; the placeholders in curly brackets are listed in the tooltip of texts.
    [Serializable]
    public class Texts
    {
        [Header("Guided experiment")]
        public string experimentOperationsTitle = "How to operate";
        [TextArea(1, 4)] public string experimentCommandControlsText = "Hold a controller trigger to speak, point with " +
            "your other hand, then release.";
        [TextArea(2, 5)] public string experimentPostHocControlsText = "Wait until the drone finishes. If wrong, hold " +
            "the trigger, give your correction, then release. If right, say \"yes\", give a thumbs up, or touch Right.";
        [TextArea(2, 5)] public string experimentDuringNoFeedbackControlsText = "While the drone moves, hold the " +
            "trigger, give your correction, then release. It keeps moving and does not reply.";
        [TextArea(2, 5)] public string experimentDuringWithFeedbackControlsText = "Hold the trigger to stop the " +
            "drone. Give your correction while pointing, then release to continue.";
        [Tooltip("Legacy multi-page introduction text. Experiment now uses the concise operation fields above.")]
        public string experimentOverviewTitle = "Welcome to the experiment";
        [TextArea(4, 10)] public string experimentOverviewText = "Help the drone move toys into numbered boxes. It may " +
            "make mistakes; each condition uses a different way to correct them.\nWe will introduce every condition " +
            "before you start.\nOrder: {order}.\nThe experiment follows this order automatically. When a condition " +
            "changes, its operating instructions appear again.";
        public string experimentConditionIntroTitle = "How to operate: {condition}";
        public string experimentBeginButton = "Begin experiment", experimentBeginButtonDetail = "continue to the first condition  (F6)";
        [TextArea(2, 5)] public string selectionRegionHelp = "The large green floor circle shows a search area and can " +
            "contain several toys. Point toward the area while speaking. If the drone chooses the wrong toy, add its " +
            "color or position when correcting it. The circle stays the same size.";
        [TextArea(2, 5)] public string experimentTransitionText = "The previous condition is complete. The next condition " +
            "has been selected automatically. Read the instructions below, then press Start when you are ready.";
        public string experimentCompleteTitle = "Experiment complete";
        [TextArea(1, 4)] public string experimentCompleteText = "You have completed all conditions. Thank you!";
        public string experimentFinishButton = "Finish", experimentFinishButtonDetail = "end the session  (F6)";
        public string experimentExitButton = "End experiment", experimentExitButtonDetail = "end this session  (F9)";
        public string experimentExitTitle = "End the experiment?";
        [TextArea(1, 4)] public string experimentExitText = "Completed tasks will be saved. The current task will stop. " +
            "Starting Experiment again begins a new sequence.";
        public string experimentConfirmExitButton = "Yes, end", experimentKeepGoingButton = "Keep going";

        [Header("Menu")]
        public string menuTitle = "Choose a condition";
        [TextArea(1, 4)] public string menuText = "Participant {participant}. Suggested order: {order}.";
        [Tooltip("The conditions' names on the panels; the logs keep Voice, Gesture and Voice + Gesture.")]
        public string voiceName = "Voice", gestureName = "Gesture", voiceAndGestureName = "Voice + Gesture";
        [Tooltip("Below the condition's name on its menu button.")]
        [TextArea(2, 4)] public string voiceButtonText = "Hold a trigger and talk\n{progress}  (1)",
            gestureButtonText = "Point at a toy, then a box\n{progress}  (2)",
            voiceAndGestureButtonText = "Talk and point\n{progress}  (3)";
        [Tooltip("{progress}: no command of the condition done yet, some, all.")]
        public string notStarted = "not started", partlyDone = "{done} / {total} done", allDone = "done √";

        [Header("Correction conditions (all with voice and pointing)")]
        [Tooltip("The correction conditions' names on the panels; the logs keep Post-hoc, During (no feedback) and " +
            "During (feedback).")]
        public string postHocName = "Correct afterwards", duringNoFeedbackName = "Correct on the way",
            duringWithFeedbackName = "Stop and correct";
        [Tooltip("Below the condition's name on its menu button; {key} is its key, by its place in the order.")]
        [TextArea(2, 4)] public string postHocButtonText = "it listens once it is done\n{progress}  ({key})",
            duringNoFeedbackButtonText = "it listens while it works\n{progress}  ({key})",
            duringWithFeedbackButtonText = "the trigger stops it\n{progress}  ({key})";
        [Tooltip("The introduction of each correction condition, also on the last page of the pointing tutorial.")]
        [TextArea(3, 12)] public string postHocIntroText = "Give the drone each command with your finger and your voice: " +
            "point at a toy, then at a box, and keep your finger still; or hold a trigger and talk while you point (\"put " +
            "this into box 3\").\nThe drone may get things wrong. While it is working it does not listen. When it has " +
            "finished, check what it did: if it is wrong, hold the trigger and tell it what to change, pointing if you " +
            "like (\"no, this box\", \"not this one, that one\"); it will do it again. If it is right, say \"yes\", give a " +
            "thumbs up or touch Right on the left.\nYou will do {total} trials.{next}";
        [TextArea(3, 12)] public string duringNoFeedbackIntroText = "Give the drone each command with your finger and your " +
            "voice: point at a toy, then at a box, and keep your finger still; or hold a trigger and talk while you point " +
            "(\"put this into box 3\").\nThe drone may get things wrong. You can correct it while it is working: hold the " +
            "trigger and tell it what to change, pointing if you like (\"no, put it there\", \"the pink bear\"). It will " +
            "not stop or answer, but it changes what it does on the way.\nYou will do {total} trials.{next}";
        [TextArea(3, 12)] public string duringWithFeedbackIntroText = "Give the drone each command with your finger and your " +
            "voice: point at a toy, then at a box, and keep your finger still; or hold a trigger and talk while you point " +
            "(\"put this into box 3\").\nThe drone may get things wrong. To correct it while it is working, hold the " +
            "trigger: it stops at once and turns to you. Tell it what to change, pointing if you like (\"no, box 5\", " +
            "\"not this one, that one\"), and let go of the trigger: it carries on toward the new target.\nYou will do " +
            "{total} trials.{next}";
        [Tooltip("The same introductions with Point With Ray Only (UserStudy): the finger only shows its ray, nothing is " +
            "chosen by resting it, and no pointing tutorial comes first.")]
        [TextArea(3, 12)] public string postHocRayIntroText = "Give the drone each command by voice: hold a trigger and " +
            "talk, pointing at what you mean if you like (\"put this into box 3\").\nThe drone may get things wrong. While " +
            "it is working it does not listen. When it has finished, check what it did: if it is wrong, hold the trigger " +
            "and tell it what to change, pointing if you like (\"no, this box\", \"not this one, that one\"); it will do it " +
            "again. If it is right, say \"yes\", give a thumbs up or touch Right on the left.\nYou will do {total} " +
            "trials.{next}";
        [TextArea(3, 12)] public string duringNoFeedbackRayIntroText = "Give the drone each command by voice: hold a " +
            "trigger and talk, pointing at what you mean if you like (\"put this into box 3\").\nThe drone may get things " +
            "wrong. You can correct it while it is working: hold the trigger and tell it what to change, pointing if you " +
            "like (\"no, put it there\", \"the pink bear\"). It will not stop or answer, but it changes what it does on the " +
            "way.\nYou will do {total} trials.{next}";
        [TextArea(3, 12)] public string duringWithFeedbackRayIntroText = "Give the drone each command by voice: hold a " +
            "trigger and talk, pointing at what you mean if you like (\"put this into box 3\").\nThe drone may get things " +
            "wrong. To correct it while it is working, hold the trigger: it stops at once and turns to you. Tell it what " +
            "to change, pointing if you like (\"no, box 5\", \"not this one, that one\"), and let go of the trigger: it " +
            "carries on toward the new target.\nYou will do {total} trials.{next}";

        [Header("Between conditions")]
        public string breakTitle = "{condition}: all {total} trials done √";
        [TextArea(1, 4)] public string breakText = "Take a short break. Next: {nextCondition}.";
        public string allConditionsDoneTitle = "All conditions done √";
        [TextArea(1, 4)] public string allConditionsDoneText = "Thank you!";

        [Header("Checking the result (Correct afterwards)")]
        public string hudReviewTitle = "Check the result";
        public string rightButton = "Right √", rightButtonDetail = "the drone got it right  (F6)";

        [Header("Microphone trouble (on the Menu button panel)")]
        [Tooltip("Shown when a press of the trigger brought no sound at all, until one brings sound again. Over Link the " +
            "headset microphone sends only silence at times after the headset was taken off for a while; taking it off " +
            "for a second and putting it on again fixes it.")]
        public string microphoneTroubleTitle = "No sound from the microphone";
        [TextArea(1, 4)] public string microphoneTroubleText = "Lift the headset off your face for a second, put it back " +
            "on, then try again.";

        [Header("Voice introduction")]
        public string introTitle = "{condition}";
        [TextArea(3, 10)] public string introText = "Talk to the drone: hold the trigger of either controller while you " +
            "speak, and let go when you are done. For example: \"Put the pink bear into box 2.\" If it asks you " +
            "something, hold the trigger and answer. If it does something wrong, hold the trigger, say \"stop\" and tell " +
            "it what to change.{next}";
        [Tooltip("Also on the last page of the gesture tutorial.")]
        public string startButton = "Start", startButtonDetail = "touch to begin  (F6)";

        [Header("Gesture tutorial")]
        public string pointTitle = "Tutorial 1 / 3: point";
        [TextArea(2, 8)] public string pointText = "Hold up one hand. Stretch your index finger and curl the other " +
            "fingers into your palm, as when you point at something. {ray}";
        [Tooltip("{ray}: with Show Pointing Ray on, and off.")]
        [TextArea(1, 4)] public string rayShown = "A thin ray comes out of your fingertip, along your finger.",
            rayHidden = "You will not see where you point: aim with your finger as you naturally would.";
        [Tooltip("Added on a new line while no hand has been seen.")]
        public string noHandSeen = "(No hand seen yet: hold your hand up in front of you.)";
        public string toyTitle = "Tutorial 2 / 3: choose a toy";
        [TextArea(2, 8)] public string toyText = "The drone asks \"Which one do you want?\" Point at any toy and keep " +
            "your finger still. {hold}";
        public string boxTitle = "Tutorial 3 / 3: choose a box";
        [TextArea(2, 8)] public string boxText = "Now it asks \"Where should I put it?\" Point at one of the numbered " +
            "boxes and keep still. {hold} This is practice: the drone will not move.";
        [Tooltip("{hold}: with Show Pointing Target on, and off.")]
        [TextArea(1, 4)] public string holdWithBar = "The bar above it fills up; when it is full, it is chosen.",
            holdWithoutBar = "Keep pointing for about a second; the drone then tells you what it understood.";
        public string readyTitle = "Ready!";
        [TextArea(3, 12)] public string gestureReadyText = "In the study, point at the toy, then at the box. If the " +
            "drone took the wrong toy, point at the right one before you choose a box. If it goes to the wrong box, " +
            "raise your palm or look at it, and point at the right box. When it asks you something: thumbs up = yes / " +
            "continue, thumbs down = no / cancel.{next}";
        [TextArea(3, 12)] public string voiceAndGestureReadyText = "In the study, point at the toy, then at the box. If " +
            "the drone took the wrong toy, point at the right one before you choose a box. If it goes to the wrong box, " +
            "hold the trigger and say \"stop\", raise your palm or look at it, and point at the right box. When it asks " +
            "you something: thumbs up = yes / continue, thumbs down = no / cancel.\nYou can also talk: keep a controller " +
            "in your other hand and hold its trigger while you speak, e.g. \"put this into box 3\" while pointing at a " +
            "toy, or \"put the bear there\" while pointing at a box.{next}";
        [Tooltip("The Voice + Gesture introduction with Point With Ray Only (UserStudy), shown without the tutorial.")]
        [TextArea(3, 12)] public string voiceAndGestureRayText = "Talk to the drone and point: hold the trigger of a " +
            "controller while you speak, and point with your other hand at what you mean, e.g. \"put this into box 3\" " +
            "while pointing at a toy, or \"put the bear there\" while pointing at a box. If it asks you something, hold " +
            "the trigger and answer. If it does something wrong, hold the trigger and say \"stop\" (or raise your palm, or " +
            "look at it), then tell it what to change.{next}";
        public string skipButton = "Skip tutorial", skipButtonDetail = "(F7)";
        public string practiceAgainButton = "Practice again", practiceAgainButtonDetail = "(F7)";

        [Header("After each command")]
        public string commandDoneTitle = "Ready for the next task?";
        [TextArea(1, 4)] public string commandDoneText = "Press Continue when you are ready.{next}";
        public string continueButton = "Continue", continueButtonDetail = "(F6)";
        public string conditionDoneTitle = "Condition complete";
        [TextArea(1, 4)] public string conditionDoneText = "This condition is complete. Thank you!";
        public string backToMenuButton = "Back to menu", backToMenuButtonDetail = "(F6)";
        [Tooltip("{next}: added on a new line when the next command has an instruction (Voice Tasks etc.).")]
        public string nextTask = "Next: {task}";
        [Tooltip("{task} for a command without an instruction.")]
        public string anyTask = "give the drone your next command.";

        [Header("Menu button panel, during a condition")]
        public string hudIntroTitle = "Introduction";
        public string hudTutorialTitle = "Tutorial", hudCommandTitle = "Command {n} / {total}",
            hudDoneTitle = "{done} / {total} done";
        public string hudText = "{condition}", hudCommandText = "{condition}: {task}";
        public string menuButton = "Menu", menuButtonDetail = "back to the menu  (F9)";
        public string confirmTitle = "Back to the menu?";
        [TextArea(1, 4)] public string confirmText = "This condition stops here; the finished commands are kept.";
        public string yesButton = "Yes, menu", yesButtonDetail = "(F9)", noButton = "No", noButtonDetail = "(F7)";
    }

    [Tooltip("Seconds after a panel shows new buttons (or appears in front of the participant) before they can be " +
        "pressed, by touch, click or key; they are dimmed until then, and a finger still on a button by then has to " +
        "leave it first. So the touch that pressed one panel's button does not press the next panel's too.")]
    [Range(0f, 2f)] public float buttonDelaySeconds = .6f;

    [Tooltip("Everything the panels say. Filled in when shown: {total} commands (trials) per condition, {done} done, " +
        "{n} the one in progress, {condition} the condition's name, {nextCondition} the next one in the order, " +
        "{participant}, {order} the order of the conditions, {progress} a menu button's progress, {key} its key, {task} " +
        "the trial's instruction (or Any Task), {next} Next Task on a new line when the next trial has an instruction, " +
        "{ray} and {hold} the sentence that matches Show Pointing Ray and Show Pointing Target.")]
    public Texts texts = new Texts();
}
