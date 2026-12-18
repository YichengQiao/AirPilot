# Speak to AirPilot

Choose the practice window, hold **Ctrl + Alt + V**, say **“Highlight Title”** and release. Check the transcript before pressing **Enter**. The microphone button works the same way. Use **Esc twice** or the stop button to cancel.

## Offline speech in source builds

In **0.3.0-dev**, open **Offline speech** on the welcome screen or in the voice menu. The public v0.2.0 ZIP uses the [Windows recognizer](#windows-speech) or a separately configured service.

1. Read the [model license](https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE). Choose **Download, enable and test** for about 258 MB from Hugging Face and PyPI. Alternatively, choose **Import an existing cache** and select `model.int8.onnx` from the source launcher's `.build\sense` folder. Keep the matching tokens, license and core wheel together.
2. Check the sample and transcript. Setup uses a Windows synthesis voice when available. It records no microphone input and issues no commands. If no voice is installed, the sample is skipped.
3. Choose a practice note. Hold the microphone button, say “Fill Notes with Green” and release. Check the text before pressing Enter. For spoken corrections, start **Listen** in **Preview**.
4. To change languages or restore your previous recognizer, open **Offline speech** again. The selected recognizer lasts until you quit or change your speech configuration. On the next launch, enable it again to reuse the verified files.

The x64 app runs SenseVoice Small in a local child process with up to four CPU threads. It uses no Python or speech server. Audio goes to this process over pipes. Separately approved planner requests can still include text or window data. The script-based bilingual launcher keeps its own speech settings.

If the worker stops, re-enable it explicitly. If a pack fails verification, **Check and set aside a damaged pack** preserves a damaged folder with a new name. Return to setup to download or import again. An in-use pack, a valid pack or a folder with unrecognized entries stays in place. [Cache paths and checks](local-speech.md#面板内启用离线语音)

## Input modes

| Workflow | What happens |
| --- | --- |
| Hold to talk | Records while held, up to 60 seconds. Check or edit the transcript in the prompt field before submitting it. |
| Listen or Voice menu → Hands-free listening | With a window selected, submits each recognized phrase until stopped. Start in Preview. **Stop task** keeps listening. **End voice** turns off listening and cancels the task. |
| Voice menu → Dictate into an empty field | Choose a field and approve one phrase in Background. The destination sees drafts before the final transcript. |
| Voice menu → Dictate two phrases | Approve both phrases for one empty field. The review tells you whether the microphone stays on between phrases. |
| Voice menu → Voice scrolling | Approve one visible scroll area for up to 30 seconds. Pause keeps the microphone open. Stop ends the session. |
| Voice menu → Voice toggle | Review one checkbox and one direction. Listen for one phrase for up to 20 seconds. A click may happen before the phrase ends. |
| Voice menu → Transcribe a WAV file | Transcribes one file for review. Use 16-bit PCM, mono or stereo, 8–96 kHz, up to 60 seconds. |
| Settings → Speak replies | Uses an installed Windows voice. Beginning a new recording interrupts playback. Listening suppresses playback so the assistant does not hear its own answer. |

If a spoken request needs a planner, you can review or exclude [custom instructions](models.md#custom-instructions) on the permission card. A typed correction replaces the pending request. Listening can continue after a reply.

With the built-in bilingual launcher, Whisper can start transcribing an English hands-free command during a quiet pause. AirPilot waits for the actual end of the phrase and checks every audio byte before using that result. If the recording matches, a slow request can finish without sending the same audio to Whisper twice. [Local speech details](local-speech.md)

### Type during a voice action

**Source builds only.** Type in AirPilot during voice scrolling, dictation or a voice toggle. The first character ends that voice action. Press Enter or click Send. AirPilot waits for the old task to finish and checks the window and tab before processing the new command. A new edit needs its own approval. Start listening again to use voice.

For example, allow voice scrolling in the item list and say “Scroll down”. Once the list moves, type “Fill Notes with Gold” and send it. Check that the review names Notes and Gold. Editing the pending draft or clicking Cancel withdraws the submission. Restoring its original text does not resend it.

<img src="media/live-composer-en.png" alt="The compact voice scrolling panel keeps the command box and Stop button visible" width="446">

If you switch windows or tabs, check the retained draft before resending it. An edit already sent to an app can finish later. If AirPilot could not verify it, check the result first. When following a highlight, typing or starting a new utterance also retires the old review button. [Bilingual trials and timings](parity.md#语音操作中途改用键盘)

### Stop a task and keep listening

Select a window, send or clear any draft, then click **Listen**. During a review, click **Stop task** or say “Drop this task” or “Drop the current task” on its own. You can also type the phrase and click Send. The review expires and the microphone stays on. Your selected window and any window pair stay in place. To end the task and close the microphone, click **End voice**, say “Stop” or press **Esc twice**.

Try “Fill Notes with Red” in Background. Before confirming, say “Drop this task”. Then say “Fill Notes with Green”. Check the new review and approve just Green. You can also type a replacement directly and click Send or press Enter. Clicking **Stop task** leaves an unsent draft in the prompt. Clear or submit it before giving another spoken command.

Speech onset can interrupt work before recognition finishes. Only a complete, standalone phrase counts as a task control. A phrase entered as a field value or spoken during dedicated dictation stays text. Completed edits stay in place, and an action already sent may finish. Check the target before retrying.

For a short fill or append in Background, check the selected Edge tab and the exact replacement on the approval card. AirPilot can edit a supported field even when a different window is in front. It checks the current page and old value again before sending the change. If it reports that the write was sent but could not be verified, inspect the field before trying again. AirPilot stops the remaining steps, including Save.

### Live captions

Select a window, stay in **Preview** and choose **Listen**. Say “Fill Notes with Green”. When AirPilot detects speech, the bars above the prompt follow the volume of recent audio. If the recognizer sends partial results, you’ll see them beside **Listening**. A long caption scrolls to the latest words, even in compact view.

The local SenseVoice and Whisper routes can show **Transcribing** between the end of a phrase and its final result. This stage may pass in less than a frame. Windows Speech does not report a separate boundary here. A short command can finish before any text appears. Check the full preview before approving an edit. Early words can change.

Type to take over the prompt. That phrase can no longer submit an edit, even if you erase the draft before its final transcript arrives. You can still say “Stop”. Captions stay out of the draft and command history. A new phrase, a mode or window change, or stopping the task clears the caption. If one local partial request fails, AirPilot skips further attempts for that phrase and can try again on the next one while listening stays active.

[Live panel during synthesized speech](media/listening-caption-en.png) · [Long caption in compact view](media/listening-compact-en.png) · [Windows measurements](parity.md#持续聆听的字幕和音量) · [First request and verified clicks](parity.md#首段识别与短口令回读)

### Live outlines

Say “Click Save” while listening. Once the name matches a unique, visible button, a temporary outline can appear before you finish the command. The outline only shows what AirPilot heard. It can't click, approve a change, or give “it” a target in the next phrase.

If another window covers the button while you're speaking, AirPilot checks it again during the next screen sample. A hidden target loses its outline even if the recognizer hasn't sent more words. Moving the covering window away won't restore the old marker on its own. The same applies to a checkbox or a field while you're dictating its value. [Windows trials](parity.md#说话时的临时标注和遮挡)

### Edit an unmatched transcript

When a local voice command cannot find a control, choose **Edit transcript** to put the last complete transcript back into the empty prompt. Correct the field name or value and press **Enter** to submit. The button also appears for a rejected switch-back phrase. Editing alone sends nothing and leaves the selected window in place.

The button disappears when you start typing, speak again, change mode, unpair the windows or stop listening. Clearing the prompt does not restore an old button. Only a single line of up to 512 characters is eligible. If no words were recognized, repeat the request or type it.

If you see the one-minute prompt, you can keep a short value and name the correct field in your very next phrase. For example, after “Fill Color with Red” on a form with no Color field, say **“Use Notes instead”**. Wait for the new preview or review. This works for an explicit local fill or set command in Preview or Background. If the verb was misheard, the field was protected or the minute has elapsed, edit the transcript or repeat the full instruction.

### Review two English drafts

In Preview or Background, an independent English fill command can produce two drafts while continuous listening is on. The offline recognizer reads the same complete utterance a second time with extra leading silence. AirPilot highlights the different first words only when the remaining text matches exactly. **Both versions can be wrong.** Check the field and value, including case, numbers and punctuation.

Say the entire request again, for example “Please fill Title with Red”, to replace both drafts. Or select **Edit transcript** or **Edit alternative**. Check the exact text in the prompt and press **Enter** to submit it. Choosing a draft does not submit, approve or save it to history. Neither version supplies the value for a follow-up. [Windows measurements and counterexamples](parity.md#英文填写口令的复听与重说)

### Correct a request before the preview appears

Say “Fill Notes with Green”, pause briefly, then say **“Use Title instead”**. The intended result is Green in Title. To change only the text, try **“Change to Gold”** as the second phrase. Wait for the revised preview before saying **“Review this step”**. Confirm the highlighted field and exact spelling before approving.

This works for one short, explicit replacement in Preview or Background. The second phrase can begin while the first is still being transcribed. Both complete phrases must be available and the controls must still match. If the recognizer joins the phrases, an explicit punctuation break can separate the correction. The built-in Chinese recognizer can also check one short pause by listening again to each part in memory. When **Heard in two parts** appears, compare both parts with the original transcript above them.

If a field is ambiguous, a value changes, or the wording is unclear, give the whole instruction again. To enter a literal phrase containing a correction, quote the value or use **Edit text**. When returning to a paired window, wait for the first preview or review in that window before changing the field. [Windows results and limitations](parity.md#连续说两句时的改口)

### Review a spoken preview

1. Select the [practice form](../tests/fixtures/lab.html) in Edge. Leave **Preview** selected, click **Listen** and say “Fill Notes with Red”. Wait for the completed preview and the outline around Notes.
2. To keep Red and change the field, say **“Use Title instead”**. Check that the outline moves to Title. To change the text in the current field, say **“Change to Gold”**.
3. Say **“Review this step”** while the replacement preview is visible, or click **Review in Background**. AirPilot switches to Background and checks the window, field, original value and visibility again. Check the new card and choose **Run once** or **Cancel**. Background stays selected.

**Source build only · Type over a spoken preview.** While listening in Preview, say “Please fill Notes with Green”. Wait until the proposed replacement is visible. Type “Change to Gold”, “Use Title instead” or “Review this step” and press Enter. The first character retires the old button. AirPilot checks the field again before showing the new preview or a separate review. You can switch between voice and typing on successive previews. Writing always needs approval.

The draft keeps the link for up to 60 seconds. Clearing the box, starting a new utterance, changing modes or ending the session drops it. This shortcut applies to replacing text only. If the field has moved or changed, name the field and value again.

You can also change the field while a spoken replacement is awaiting approval, including after switching back to a paired window. Starting the next phrase retires the old offer. Say the full name of a different, unique editable field. If the control or value changed, repeat the complete instruction. These short replies stay local and out of command history. [Windows measurements](parity.md#语音改填字段和核对预览)

Use the **button** for a single spoken append, check or uncheck, such as “Check Pin”. It keeps the requested state. It cannot start a dedicated voice toggle. To change an append request, name the field and the text explicitly. A new utterance, typing in the prompt, switching windows, ending the session or losing the outline retires the old button. If it disappears, make a fresh request. Commands from a model and multi-step plans are excluded.

### Keep the original text or edit it

When you start saying “Fill Notes …”, a temporary outline can show which field AirPilot heard. If you change the name while speaking, it checks the latest field. The outline can't approve a write or serve as the target of “Type here”. To refer to the field later, explicitly ask “Highlight Notes” first.

With **Listen** on in Background, say “Fill Notes with Green”. Suppose the recognizer returns `green.` and the review shows `Green`. Check the value after the arrow. The other version appears just below it.

- Say or type **“Use the original”** to keep `green.`, including the period. **“Use the suggestion”** switches back to `Green`. You can also click the corresponding button. Give each instruction on its own.
- To keep just `green`, choose **Edit text**. Type the exact value in the editor and press **Enter** or choose **Review text**. **Discard changes** returns to the previous value for review. The editor treats “Click Save” as literal text.
- Check the new card and choose **Run once**. Switching versions or opening the editor retires the old approval. A new review checks the same window and field again. If you start talking during an edit, the unfinished text is discarded.

The original is the field value extracted from the recognized command, after any explicit correction. It may contain recognition errors. Short English display values can receive a suggestion. The editor is available for a single local spoken fill or append into a readable, unrestricted field. It accepts one visible line of up to 512 UTF-16 code units, including existing text for an append. A typed request, multi-step plan, model proposal or dedicated dictation has its own review flow. [Windows trials](parity.md#语音填写时保留原文)

### Switch windows while listening

During hands-free listening, click the window name at the top of the panel. You can also say or type “Switch windows” on its own. Finish any draft in the prompt first. If an action is running, stop it before switching. Opening the window list turns off the microphone and cancels any pending approval.

Choose a window yourself. **Switch & listen** starts a fresh session with the same speech settings once AirPilot verifies the window. **Resume here** starts over in the original window. **Back** leaves the microphone off. Earlier commands do not carry over. During dictation, “Switch windows” is part of the text.

#### Go back and forth without reopening the list

1. While listening, open the window list. Check **Pair for this session** and choose a different window with **Switch & listen**. The box starts unchecked. Pairing alone does not turn on the microphone.
2. Verify both titles and process IDs. Say or type **“Switch back to the previous window”** to change the target without bringing it to the foreground. Repeat to return. Listening continues.
3. You can include a single field in the same request. Try **“Switch back to the previous window and highlight Notes”**. Once the outline appears, “Type Orchid here” refers to the new field. To go straight to a review in Background, try **“Switch back to the previous window and fill Notes with Red”**. Switching cancels the old approval and clears the previous field reference. Check the destination and exact replacement before approving. [See the Windows results](parity.md#一句话切回并操作指定字段).

If you see **“Could not verify the page”**, the switch has already finished. Check the selected tab. When the page is ready, say **“Fill Notes with Blue”** as a new request. Repeating the switch would take you back to the other window. AirPilot will not retry the discarded edit.

In Preview, say the same fill command. Wait for the Notes outline in the destination window and say **“Change to Gold”** as your next phrase. Choose **Review in Background**, check the window name and value, then choose **Run once**. Starting the correction retires the Red preview. Unpairing cancels any pending paired review, including a correction still being transcribed.

Use the full name of one editable field and a short value. The combined command accepts letters, digits, Chinese characters and spaces in values up to 80 characters. For punctuation, longer text or a sequence, switch first and give the instruction separately. The app waits for a complete transcript, then checks the other window locally. If the field is missing, duplicated or protected, AirPilot stays in that window without writing. It does not send the request to a planner or add it to command history. In Preview and Guide, a fill request only shows the proposed action.

Use **Unpair windows** on the pairing card to keep listening here. **Stop**, reopening the window list, or starting another recording ends the pair. A changed title, a closed window or a different process will prevent a return. Pairing identifies the two windows. Browser tabs can still change, so check the current page before approving an action. Saying “Switch back” can be transcribed as the noun “switchback”. Use the full command above.

### Copy a field to another window

**Source build only · Copy to a paired window.** Pair two windows while listening. With the source selected in Background, say or type “Copy Code into Notes in the paired window”. This request lets AirPilot check both fields locally. Review the proposed value, or say “Use Title instead” for a fresh review within the original 60 seconds. Approve once to replace the destination and verify its value. Listening stays at the source. “Another window” still asks you to pick one.

In our English synthesis test, “to Notes” sometimes became “denotees”. If **Edit transcript** appears, it only restores the words for editing. Check both field names and submit the corrected request. [Windows test results](parity.md#键入修改语音预览与配对复制)

Select a window with a short, readable **Code** field. In Background, say or type “Copy Code to Notes in another window”. Choose the destination yourself. The list shows window titles, process IDs and window handles. AirPilot reads the destination fields only after you choose a window. Check both identities and the full replacement before pressing **Run once**. Choosing a window grants no permission to write.

While the card is open, type “Use Title instead” and press **Enter**, or say it during hands-free listening. The old card closes as soon as speech starts. AirPilot checks both windows again and asks you to approve the new field. Both cards share the original 60-second deadline. If a window or field has changed, the reply is unclear or the deadline has passed, start the copy again. A correction cannot change windows or authorize a write.

This replaces one uniquely named field. Each field must be readable in full and contain at most 512 UTF-16 code units. Protected fields and source text with hidden formatting controls are excluded. The field value stays on this PC and bypasses the clipboard and planner. Speaking again while listening hands-free can interrupt the copy until the write is sent. AirPilot cannot recall a write already sent. Later commands still go to the original window. To change that, say “Switch windows”.

### Ask for a specific checkbox state

Select the window in **Background**. You can type or use hands-free listening. In the [offline form](../tests/fixtures/lab.html) with `?lang=en`, try these three commands one at a time.

1. Say **Check Pin**. A provisional outline may appear while the recognizer finishes. Review the checkbox name, window and **Unchecked → Checked** on the approval card. Choose **Run once**.
2. Repeat **Check Pin**. If the box is still checked, AirPilot reports **Already checked** and leaves it alone.
3. Say **Uncheck Pin**. Verify **Checked → Unchecked** and approve separately. You can keep listening without starting a new recording.

Use the exact name of one fully visible, unambiguous checkbox. Sensitive options, such as permissions and payments, are excluded. Preview and Guide can outline the target. Each write requires Background mode and a complete command. Speaking again cancels a pending approval. Changes to the target or its state invalidate the original request. If AirPilot cannot verify the result, check the box yourself before asking again. It will not retry automatically.

To approve one direction **before** speaking, use [Voice toggle](#voice-toggle).

### Voice toggle

1. With the [local speech models](local-speech.md) ready, start [Start-Dictation.cmd](../Start-Dictation.cmd) and choose English. Open the [offline form](../tests/fixtures/lab.html) in Edge and append `?lang=en` to the local file URL. Without the query, the file opens a different exercise.
2. Select that window in **Background**. Enter “Voice toggle Pin” or choose **Voice toggle** in the voice menu and select **Pin**. In Preview or Guide, select **Review in Background** to continue.
3. Check the outline, window, recognizer and proposed direction. If Pin is unchecked, choose **Allow voice check**. Wait for **Ready to listen** and say “Check this box for me, please”. For the reverse direction, start again, approve **Allow voice uncheck** and say “Uncheck this box”.

**If you might change your mind mid-sentence, select “Wait for the full phrase before clicking” before you approve.** The choice applies to this request only. AirPilot waits for a complete match and leaves the box alone if it hears “Check this box and save”. It can still stop early on a cancellation or a command in the opposite direction. Windows speech recognition always waits for the final transcript.

By default, the bilingual launcher can act while you speak. Only approve a change you are comfortable making immediately. A longer phrase may start with a valid command and a recognizer can mishear a similar word. AirPilot listens for one phrase for up to 20 seconds. It requires a matching final or successive complete matches with new voiced audio. For “box”, “checkbox” or “选项”, the last voiced frames in the matching previews must end at least 125 ms apart. Silence and repeated copies of the same audio do not count. A conflicting preview breaks the streak. This caught some [similar-sounding words in local trials](parity.md#语音开关的近音误识别). Short phrases can finish before verification.

**Click sent · Verifying** means the app has returned from the click request. AirPilot then checks the same checkbox and reads the page again. **Verified** appears only after both checks succeed. If the box moves during verification, inspect the page before trying again. AirPilot won't repeat the click. [Windows measurements](parity.md#点击进度和回读)

Move the pointer, type or press **Stop** to interrupt. If the check state, page or target no longer matches at the last check, AirPilot stops. A click already sent cannot be recalled. If the final differs or the result is uncertain, check the page yourself. AirPilot will neither undo the click nor try it again.

The checkbox must be fully visible with a unique, readable name and a definite state. Known sensitive labels such as consent or payment are excluded. A label cannot tell AirPilot every effect a page might trigger. This mode cannot choose another control, click Save or send text to a planner.

### Voice scrolling

Open either practice file in Edge and add `?lang=en` to the local URL. Place Edge and AirPilot side by side so the panel leaves the entire scroll area visible. Select the Edge window in Background.

- **Whole page.** Open [As the tide goes out](../tests/fixtures/page-scroll.html) and enter “Voice scroll the page”. AirPilot requires a verified, scrollable Edge document. It never falls back to an embedded list named “Page”.
- **Embedded list.** In [From snow to sea](../tests/fixtures/voice-scroll.html), enter “Voice scroll Item list”. You can also choose **Voice scrolling** from the voice menu or say “Start voice scrolling” in hands-free mode. When several areas qualify, pick one. A list named “Page” appears as **Area · Page**.

In Preview or Guide, select **Review in Background** first. Check the outline, app and recognizer. Each scrolling session needs separate approval. Choose **Allow voice scrolling** to start a new microphone session and wait for **Ready to listen**.

Say “Scroll down” or “Scroll up” to keep moving. For a single step, try the example shown under **One step**. The panel suggests “Please scroll down a little” near the top and “Please scroll up a bit” from halfway down. You can still choose either direction. Try “Speed up”, “Slow down”, “Pause” and “Resume”. At the top or bottom, give a new direction. “Resume” alone won't move the page away from the edge.

A new phrase pauses movement while AirPilot listens. An unclear phrase leaves it paused. The microphone stays on during pauses, which count toward the 30-second limit. To end the session, say “Stop” or “Stop, stop”, choose **End scrolling**, move the mouse, press a key or press Esc twice.

Two matching interim directions can move the area by half a view before you finish. A scroll already sent to Windows can finish after you pause or stop. A later correction cannot undo it. Scrolling can load more content. A change in page, area or scroll position can end the session. AirPilot uses the app’s accessibility controls. It does not click, type, capture images, send these words to the planner or save them in command history.

AirPilot may start checking the approved page when it hears “Scroll” or “Please, scroll”. Neither phrase counts as a direction. With the local speech launcher, the second match must include new voiced audio. Extra silence cannot confirm a move. An empty or failed preview clears any tentative direction and cancels a step that has yet to be sent.

In [local Edge tests](parity.md#短口令的滚动时机), the first movement could be verified before the end of a 750 ms synthesized “Scroll up”. Some runs finished later. Your voice, the page and CPU load affect timing. Say “Please scroll up a bit” for one step. If the result is unclear, say “Pause” or “Stop” before trying again.

### Dictate one phrase

The local bilingual launcher and single-language SenseVoice can keep drafting beyond six seconds. They send complete prefixes for up to 12 seconds, then wait for the full phrase. If the recognizer changes a comma between words, updates pause until three fresh transcripts agree with the exact text already released and a longer prefix. A changed word in released text stops further drafts until the final transcript. [See the measured results](parity.md#长句听写).

Try an empty **Notes** field in the practice note. In Background, type “Dictate into Notes” or use the voice menu and choose **Dictate into an empty field**. In Preview or Guide, use **Review in Background** first. Check the outlined field, application and recognizer. Select **Dictate one phrase** and wait for **Speak now**. Try “Tomorrow morning we will review the new project plan and prepare the meeting notes.” You can also request dictation from hands-free mode. Approval ends that command session and starts a separate recording for the text. The microphone closes after one phrase. Start hands-free listening again for more spoken commands.

The panel shows tentative words as you speak. Two consecutive transcripts must agree on the beginning of the phrase before AirPilot offers a draft to the field. When recording ends, AirPilot skips any draft it has yet to send. If a write is already in progress, AirPilot checks the result before replacing it with the final transcript. An external edit or a mismatch stops dictation. Short phrases may produce only the final edit.

Dictated content is treated literally. A phrase like “Click Save” becomes text. Stop and cancel commands are reserved. A later “Change to Monday” requires a new approval.

Only use ordinary fields where temporary text is acceptable. A website or app can react to each draft or save it. **A single sentence can trigger many edits.** One 5.4-second Chinese sample produced 13 drafts and a final edit in Edge. If AirPilot cannot verify the accessibility provider on a page with a separate graphics process, dictation stops. Check the field before trying again. AirPilot never repeats an uncertain write.

The microphone and editing permission expire after 35 seconds. With the local services, roughly 650 ms of silence or 25 seconds of speech closes the phrase. A long pause can therefore finish a sentence early. Keep the window and field visible. Moving the pointer, typing or pressing **Stop dictation** cancels subsequent work. AirPilot does not undo text already sent. Review any partial or unverified result before continuing.

The default bilingual launcher uses SenseVoice previews and Whisper Base.en for the final English transcript. Chinese uses SenseVoice. Supported installed Windows recognizers can also work. This feature requires a unique, named, empty text field with a verifiable accessibility provider. It accepts one visible line of up to 512 UTF-16 units. It does not open the planner, capture a window image or add the transcript to command history. The last verified phrase remains in session for a possible correction. A later separately approved model request can include the current field value.

### Dictate two phrases

In Background, select a window with an empty Notes field. Type “Dictate two sentences into Notes” or say it while listening hands-free. You can also choose **Dictate two phrases** from the voice menu and pick a field. Check the field name and recognizer before approving **Dictate two phrases**. A one-phrase approval cannot reopen the microphone.

1. Wait for **Phrase 1 · speak now** and say the first phrase.
2. **If the microphone stays on**, pause about 0.8 seconds and continue. The local bilingual and standalone SenseVoice launchers can record the second phrase while AirPilot checks the first. About 650 ms of silence ends a phrase. A shorter pause can merge the two. A long pause in the middle can split one phrase in two.
3. **If the review says the microphone reopens**, wait for **Phrase 2 · speak now**. Windows speech and other supported configurations use two recordings. Speech in the gap can be lost.

AirPilot reads the first phrase back and rechecks the same field before writing any part of the second. Every subsequent edit keeps that exact prefix. English normally gets a space between phrases. Adjacent Chinese text needs no space. AirPilot adds no period. Recording ends at the second boundary, even if verification is still running.

Both phrases share 35 seconds and a combined limit of 512 UTF-16 code units. The destination can react to or save drafts. Continuous capture combines nearby draft updates, but a short recording can still trigger many edits. Say “Stop dictation”, move the pointer, type or choose **Stop dictation** to end the session. Use the button if speech recognition misses the stop. Previously sent edits stay in place. Check the field after a stop, outside edit or unverified result. [Windows measurements](parity.md#两句听写)

### Follow a highlight

Ask “Where is the Title field?” or say “Highlight Notes”. Wait until the outline and **Following** appear. In hands-free mode, pause between the two phrases. You can also type either one. Try “What is in it?”, “Type Friday here” or “Highlight it again”. For a visible button, try “Highlight Save”, then “Click it”. For a checkbox, try “Toggle it”.

For a single field edit, you can start “Type Friday here” or “Append Friday here” once the listening outline is visible on Notes. AirPilot must recognize two separate phrases. The first must name the field exactly, and both checks must find the same visible field in the same place with the same value. Review the field and text before approving. If the outline appeared after you started talking, name the field again. For reading, toggling or clicking, wait for **Following**.

While the panel says **Aligning the marker…**, wait for the outline. If it cannot align within two seconds, AirPilot removes it. Let the window settle and ask again by name.

Following checks the selected window's accessible controls locally for up to 20 seconds per mark. Keep the control visible. Choosing **Stop following** clears the mark. The pointer can follow a layout change. A pending approval stays tied to its original position. A detected value change invalidates the reply even if the old value comes back. Ask again by name if the mark disappears or the value needs checking.

Replies referring to the mark use local rules. They do not go to the planner or command history. Reading a supported short field shows the value in the panel. Playback is suppressed while listening. Edits, button presses and toggles each require approval. In Guide and Preview, **Review in Background** opens a new review. It does not approve the action.

### Ask about movement

Select an Edge window with a visible, named picture in Preview or Guide. With the [local vision model](models.md#following-an-object-in-edge) enabled, ask “Track the green triangle”. Review both permissions and wait for the countdown. Ask “Did it move?” or “Where is it now?” The panel reports the current position and the direction from the start. In hands-free mode it waits for the final transcript and then a fresh picture sample. “Stop tracking” ends the picture session. Choose **End voice** to end listening too.

### Correct a field while speaking

In the practice note, say **“Fill Title with Friday meeting, change to Monday morning meeting.”** If the recognizer returns both parts in one final transcript with a comma or period between them, AirPilot can offer a single command to fill Title with **Monday morning meeting**. Check the proposed field and text before approving.

This shortcut handles one explicit correction to a short, unquoted value in a named field such as Title or Notes. Quoted text, negations, possible stop instructions, extra commands and standalone “Change to…” requests retain the original transcript. Speech recognition may omit punctuation or split a pause into two separate requests. To dictate literal instructions, hold to talk and edit the transcript before sending.

### Revise an unapproved edit

Turn on hands-free listening in Background. Type “Fill Title with Old, then click Save” and press Enter. While the first review is open, say “Change to Gold”. Speech onset cancels the old review immediately. If the field still matches the original proposal, only the revised title is offered for approval. Save is dropped. A missed or overlapping phrase can require you to name the field again.

Typing a new request and pressing Enter takes priority over a pending transcript. When two phrases overlap, the newer onset supersedes an earlier unfinished request. Stop commands still cancel. Noise may interrupt a review, so use hold to talk in a noisy room. An action that has already reached the application cannot be undone by speaking.

During a [foreground form plan](native-tests.md#foreground-form-plans), a new speech onset in hands-free mode cancels the current approval before the transcript arrives. The audio worker can request cancellation even while the panel is busy. Stop with the mouse or keyboard if speech detection misses you. Check any partial field value before issuing another instruction.

### Revise a field between background steps

In Background with hands-free listening on, choose **Run all** for “Fill Title with Monday, then click Save”. A three-second countdown appears beside Save and in the panel. Say “Change to Friday” before the click. Once AirPilot verifies the first write, it can identify the field even while it checks the next step. Check the new title and approve it separately. The original Save is canceled. Declining leaves Monday in place.

The countdown applies to the final button in a hands-free Background sequence. It stops if the marker disappears or a check detects a change to the approved form. Other steps retain the shorter pause of about 650 ms. Speech detection takes time and cannot undo a click. If saving must wait for your review, choose **Run once** instead. If the field changed, name it again and check the current value.

### Find a field in a list

In 0.3.0-dev, open the [long form](../tests/fixtures/delivery.html) from disk in Edge and choose English. The exercise runs locally and resets on reload. Use sample text only.

1. In AirPilot choose that Edge window and select Background. Choose **Find** in the examples to replace just the field name, or say “Scroll the list to Delivery notes”. Hands-free listening must already be on for speech.
2. Check the window, list, group and field. In this exercise the group is **Delivery options**. Approval scrolls the list once. If the field is already visible, AirPilot can highlight it immediately. Preview and Guide leave the list in place.
3. While the highlight is visible, say “Type blue here” or type “Fill this with Blue”. Check the text and approve the edit separately. If 20 seconds pass, ask for the field again.

AirPilot checks the names of off-screen edits locally. It does not read their hidden values. The first verified visible value becomes the reference for the next request. Check existing text before approving a replacement. The field must have a unique name and belong to a named scrollable list. The field can sit inside groups within that list. If the list has its own scrolling parent, its viewport must fit inside the outer viewport. A covered list, a virtualized field missing from Windows UI Automation or a protected control can prevent verification.

After a verified edit, try “Change to Green”. Each edit needs its own approval. If the group changes or the field moves, locate the field again. If AirPilot reports that the write was dispatched but could not be verified, check the text before retrying. [Windows tests](parity.md#分组表单和内外两层滚动区)

### Answer a question

When several controls match, AirPilot labels up to 12 of them in the window and lists them in the same order in the panel. Say “Choose the second one” or type “Option 2”. For a pair in one row you can also say “Choose the right one”. The small numbers are positions in this list. The # numbers are control IDs.

In 0.3.0-dev the numbers and the list stay together for up to one minute. Keep all the numbered controls visible. If the window changes, a number disappears or AirPilot detects a cover over any choice, clear the view and ask again. When you start speaking, the old buttons retire and the answer belongs to that question alone.

Check the number in the review, then approve separately. AirPilot rechecks the whole group before acting. The original minute also limits the review. Moving a cover away after AirPilot has detected it during a spoken reply does not restore the choice. [Windows trials](parity.md#同名控件的编号与遮挡)

If hands-free listening asks which way to copy, say or type “From Body to Notes”. Name both fields. Pick the source window yourself, then review the two fields and the complete proposed text. If the fields are unclear, cancel and give a new request.

### Windows speech

Leave **Loopback Whisper URL** blank. Choose **中文 (zh-CN)** or **English (en-US)** and check that the selected code appears beside **Windows recognizers**. If missing, install the matching Windows desktop speech language or use the local service below. The microphone must be available to desktop apps. Try the WAV option separately to distinguish an audio device issue from a recognizer problem.

AirPilot uses Windows speech recognition locally. It displays partial results and combines a held recording into one transcript. Command grammars help with navigation and common calendar and note phrases alongside free dictation. Verify names, numbers and mixed-language phrases. Dictation can mistake similar sounds, and there may be no final transcript if the engine rejects the phrase.

### Local Whisper

Run a trusted local transcription service separately. Enter its full transcription URL, for example `http://127.0.0.1:8080/v1/audio/transcriptions`, the model identifier and, if needed, the service token. The host must be `127.0.0.1`, `localhost` or `[::1]`. Redirects and proxies are disabled. Use a service that accepts a multipart POST with `file`, `model`, `language` and `response_format=json` and returns a JSON string field called `text`. The default model name is `whisper-1`. This setting does not download or start a model.

Audio is converted in memory to mono 16 kHz PCM. Whisper receives the utterance on release. Hands-free mode sends speech segments after a pause or after 25 seconds of continuous speech. The local service controls its own data handling.

The [local launcher](local-speech.md) can send short rolling audio previews during hands-free listening. In bilingual mode, local SenseVoice handles Chinese and English previews. Local Whisper Base.en handles complete English phrases, held English recordings and English WAV files. Custom services receive complete segments by default. A provisional result can highlight a field or stop a task. Only a final transcript can propose an edit.

While a phrase is pending, AirPilot samples controls in the selected window locally without taking screenshots. A detected edit clears a stale pointer and invalidates the proposed write even if the field later returns to its original value. Short changes between samples can be missed. Linked spreadsheets are excluded from periodic sampling.

AirPilot does not save microphone recordings. A submitted **text transcript** may be shared with a configured planner and saved in local history if you enable it. Review settings before using private information.

## Supervised microphone trial

With the [bilingual caches](local-speech.md) installed, close the local launcher and run `.\tests\MicTrial.ps1 -Manual -Language both -Mode Both` from the source folder. The script starts its own verified loopback services. Press and hold the recording button for a held phrase. In continuous mode, click once and speak one phrase. Recording ends at the first speech boundary or after 12 seconds. Esc, loss of focus or closing the window cancels the attempt. Each prompt needs a fresh start.

The trial reports exact transcripts and proposed action matches as separate counts. It scores local commands against simulated fields. No desktop action is sent. Console output contains prompt IDs, outcomes and timings, without audio or recognized text. The in-memory check and synthetic replay are separate from human results.

## Test the pipeline without a microphone

```powershell
.\tests\VoiceTests.ps1
.\tests\VoiceBenchmark.ps1
```

The first script checks synthesis to memory, WAV import, synthetic block streaming, hold and continuous behavior, 20 stop/restart cycles, rolling preview cancellation, spoken corrections, silence segmentation, local HTTP multipart transfer, redirect refusal and remote address rejection. Missing language engines are reported as skipped.

The second script creates 30 named samples and a per-clip report in `.build\voice\benchmark`. On the development PC, **27 of 30** synthetic clips matched the expected text ignoring case, including **23 of 25** Mandarin and **4 of 5** English samples. Microsoft Huihui Desktop and Microsoft Zira Desktop generated the audio. Some examples overlap the app's command grammars. These are development checks, and their scores cannot predict accuracy with human voices or room noise.

Read the [per-clip results](voice-results.tsv). The recognizer heard “夏夜” for “下一页”, used “纪要” for “记要”, and rejected “Page up”. Hardware microphone capture, actual speaker playback and inference on a separately installed Whisper model remain separate checks.

## 中文快速上手

**0.3.0-dev 源码版**可直接在首页或语音菜单点[离线语音](local-speech.md#面板内启用离线语音)，使用本机合成示例自检。以下系统识别器和本机服务配置也适用于 v0.2.0。

在设置里选择中文识别，确认本机识别器中有 `zh-CN`。选中练习窗口后，按住 **Ctrl + Alt + V** 说「高亮标题」或「在备注填入明天上午十点」。松开后核对文字，按 **Enter** 提交。语音菜单也能导入 WAV。

「持续聆听」会自动提交每句转写，建议先使用预览模式。说「停止」、点「结束聆听」或连按两次 **Esc** 可同时结束任务和收音。没有系统识别包时可指定本机 Whisper 服务。转写在本机完成，提交的文字是否发送给外部模型取决于所选规划服务。

持续聆听从开口到识别结束，间隔抽查所选窗口的控件。双语配置下，英文临时音频片段交给本机 SenseVoice，整句交给本机 Whisper Base.en。听不清时会提示重说或键入，识别过程中改动的目标字段不会自动覆盖。简单英文显示值的格式建议会显示在审批前，键入和引号内的原文不做这种转换。中文识别器对混合英文和字母编号的表现较弱，建议用键入接续。了解[本机识别与合成语音测试](local-speech.md)。

在练习便笺里试说「在标题填入周五例会，改成周一早会」。同一条最终转写中有明确的分隔符和一次改口时，AirPilot 会保留原字段，只提议填入「周一早会」。引号内的原文、否定、疑似停止词和多条命令不会触发这项改写。停顿过长可能被听成两条独立指令，请先核对预览。

语音请求需要调用模型时，可以在授权卡查看[自定义指令](models.md#自定义指令)，或取消勾选。等待授权时键入新指令会替换原请求。得到回复后可以继续说。

内置双语启动器可在英文指令的句尾静音时让本机 Whisper 提前转写。程序等到实际断句并逐字节核对录音后才使用结果。录音完全一致时，即使识别较慢也能继续等同一次请求。[查看实测](parity.md#英文终稿的慢响应与线程对照)

## 语音操作中途改用键盘

**仅源码开发版。** 语音滚动、听写或语音开关进行中，在 AirPilot 输入框键入新指令。第一个字会结束这段语音操作。按 Enter 或点发送，程序等旧操作退出，复核窗口和标签页，再处理新指令。写入仍需单独批准。想继续用语音时，重新开启聆听。

例如，先批准项目列表的语音滚动，说「向下滚动列表，一直往下滚动」。看到列表移动后，键入「在备注填入 Gold」并发送。确认卡应只显示备注和 Gold。新指令在等待发送时，改稿或点取消都能撤回它。即使把文字改回原样，也要再次发送。

<img src="media/live-composer-zh.png" alt="语音滚动时，面板下方仍显示输入框和停止键" width="446">

切换窗口或同名标签页可能使发送失效，请核对保留的草稿。已交给应用的写入可能稍后才完成。若上一步写入无法核实，先检查目标内容，再决定是否重新发送。跟随标注时，开始输入或重新开口也会撤销旧的核对按钮。[中英文测试与计时](parity.md#语音操作中途改用键盘)

## 停止任务后继续说

选好窗口，先发送或清空草稿，再点输入框下方的「持续聆听」。在「后台」试说「在备注填入 Red」。先别批准，点「停止任务」或单独说「放弃当前任务」。旧确认会失效，原窗口和已建立的窗口配对会保留。接着说「在备注填入 Green」，核对后只批准 Green。也可以直接键入新指令，点发送或按 Enter 改口。

点「停止任务」不会清空未发送的草稿。草稿还在时，先发送或清空再说下一条。程序在检测到开口时就能中断上一条指令，等整句转写完成后才判断是否为放弃口令。「在备注填入放弃当前任务」中的口令会作为字段值处理，专门听写时也会保留原文。已经发出的操作可能完成，请核对目标窗口再重试。

在「后台」填入或追加短文本时，请先确认 Edge 选中的标签页，再核对卡片上的字段和文字。即使另一个窗口挡在前面，程序也能更新符合条件的字段。发送前会再次检查页面和原值。若提示已发送但无法核实，后续步骤（包括保存）会停止。请先查看字段，避免重复追加。

## 边说边看字幕

选择窗口，保持「预览」，点「持续聆听」，试说「在备注填入 Green」。检测到语音后，输入框上方的音量条会随声音强弱变化。识别器返回临时文字时，文字会出现在「正在听」旁边。长句优先显示最新的部分，精简视图也一样。

本机 SenseVoice 和 Whisper 在断句后、终稿返回前会显示「正在转写」。如果终稿很快到达，这个阶段可能短到看不见。Windows 系统语音不单独报告这个阶段。短口令也可能说完才出现文字。临时文字可能听错，请以整句预览为准，核对后再批准。

打字会撤下本句字幕。即使马上清空草稿，迟到的语音也不能提交本句编辑。「停止」口令仍然有效。临时字幕不会填入草稿或写进指令历史。重新开口、切换模式或窗口、停止任务都会清除字幕。如果本机临时识别出错，本句不再重试临时识别。只要持续聆听仍在运行，下一句会重新尝试。

[合成语音时的面板](media/listening-caption-zh.png) · [精简视图中的长句](media/listening-compact-zh.png) · [本机实测](parity.md#持续聆听的字幕和音量) · [首段识别与短口令回读](parity.md#首段识别与短口令回读)

## 说话时的临时标注

在「持续聆听」中说「点击保存」。如果识别器提前听清了按钮名，且页面上只有一个符合条件的可见按钮，说完之前就可能看到「聆听中」标注。这个框只提示当前识别的目标，不会触发点击或批准，也不能在下一句用「它」指代。

说话时若有其他窗口挡住目标，即使没有新的临时文字，程序也会在下一次画面检查时核实并撤下被挡住的标注。移开遮挡不会自动恢复旧框。说「勾选置顶」或边说边填备注时也会检查遮挡。[本机实测](parity.md#说话时的临时标注和遮挡)

## 编辑未匹配的转写

持续聆听时，本机找不到对应控件，或者拒绝了不明确的切回指令，可以点 **「编辑转写」**。程序把刚才的整句转写放回空输入框，保留原来的大小写和标点。改好后按 **Enter** 发送。单点编辑不会切换窗口、申请写入或自动发送。

只支持不超过 512 个字符的单行可见文字。开始打字、说下一句、改变模式、解除配对或结束聆听后，之前的按钮失效。清空草稿不会恢复旧按钮。如果没有识别出文字，请重新说或直接键入。

看到一分钟内可以改填的提示时，下一句可直接指定新字段。例如表单没有「颜色」，说「在颜色填入 Red」后，再说 **「改填备注」**，就能保留 Red。仅适用于「预览」或「后台」中动词和短文字都明确的本机填写指令。若动词听错、原字段受保护或已过一分钟，请编辑转写或重说完整指令。

## 预览出现前改口

试说「在备注填入 Green」，稍停一下，接着说 **「改填标题」**。这时应看到标题框被标出，准备填入 Green。若只想改文字，第二句说 **「改成 Gold」**，应看到备注框和 Gold。等修正后的预览出现再说 **「核对这一步」**，检查字段和文字后单独批准。

此用法适合「预览」和「后台」中的一次短文字填写。即使第一句还在转写，也可以开口改一次。程序会等两句都识别完，再检查窗口和字段。两句被听成一句时，明确的标点可分隔改口。内置中文识别器还会在符合条件时按一处短停顿分段重听，音频只在内存中处理。看到 **「分段核对」** 时，请对照上方的整句转写检查两段文字。

若听成「在备注填入 Green 改填标题」这样的一整句，既没有明确分隔符，也没有可靠的分段结果，系统会提示你重说或点 **「编辑转写」**。点击后只把整句放回输入框，修改并按 Enter 才会重新提交。继续说话会让旧按钮失效。识别器仍有可能把单词听错，请核对字段和实际文字。

字段不唯一、内容有变化或改口不清楚时，请重说完整指令。正文里本来就有「改成」或「改填」时，可用引号包住正文，或点「编辑文字」。如果正在切回配对窗口，请先等新窗口的预览或确认卡出现再改填。[实测及限制](parity.md#连续说两句时的改口)

## 从语音预览转到确认

1. 用 Edge 打开[练习表单](../tests/fixtures/lab.html)，在文件地址末尾加上 `?lang=zh`，选中该窗口。保持默认的「预览」模式，点「持续聆听」，说「在备注填入 Red」。等整句预览出现，确认标注指向备注框。
2. 想把 Red 填到另一个字段，就说 **「改填标题」**，看标注是否移到了标题框。想改当前字段的文字，就说 **「改成 Gold」**。
3. 在填写预览消失前说 **「核对这一步」**，或点「切换到后台并核对」。程序会切换到「后台」，再次检查窗口、字段、原值和遮挡。核对新卡后，点「确认执行」或「取消」。操作后仍处于「后台」模式。

**仅源码开发版 · 用键盘修改语音预览。** 在「预览」连续聆听时说「在备注填入 Green」。等屏幕显示替换内容后，键入「改成 Gold」「改填标题」或「核对这一步」，再按 Enter。输入第一个字时，旧按钮就会失效。程序重新检查字段，显示新预览或独立确认卡。可以接着说，也可以继续打字。写入前仍需确认。

这条关联最多保留 60 秒。清空输入框、重新开口、切换模式或结束会话都会解除关联。只有替换文字支持这种改法。字段移动或内容变化后，请重新说出字段和文字。

语音填写进入确认卡后也能改填，切回配对窗口后同样适用。开口即撤销旧卡，请说出另一个可编辑字段的全名。找不到唯一目标、控件或原值发生变化时，请重新说出字段和文字。改填和核对的短句只在本机处理，不进入指令历史。[Windows 实测](parity.md#语音改填字段和核对预览)

单步追加、勾选和取消勾选请用 **按钮** 核对。例如说「勾选置顶」，程序会保留你要求的状态，不会开启专门的语音开关。要修改追加操作，请重新说出字段和要追加的内容。重新开口、在输入框打字、切换窗口、结束聆听或标注消失，旧按钮都会失效。按钮消失后请重新发出指令。模型提议和多步计划不提供这个入口。

## 保留原文或编辑文字

说到「在备注……」时，程序就可能画出临时轮廓。中途改口说出另一个字段名，程序会核对最新目标。临时轮廓不能批准写入，也不能供下一句「在这里填入」指代。需要指代时，先明确说「高亮备注」。

在「后台」开启持续聆听，说「在备注填入 Green」。如果识别器返回 `green。`，确认卡可能建议填写 `Green`。箭头后面是当前准备写入的内容，下面的按钮显示另一种写法。

- 单独说或键入「保留原文」，可以保留小写和末尾的句号。说「用建议格式」可以切回 `Green`。也可以点对应按钮。
- 如果只想保留小写，点「编辑文字」，在卡片里输入 `green`，按 Enter 或点「重新核对」。点「放弃修改」会回到修改前的值，等你再次核对。这里输入的「点保存」会作为文字写入。
- 核对新卡后，点「确认执行」。换值或打开编辑器时旧确认立即失效。重新核对时会检查原窗口和字段。编辑时重新开口会中断编辑，未确认的修改会丢弃。

原文指从识别结果中提取的字段值。同一句有明确改口时，取改口后的值。原文也可能听错。简短英文显示值可能有格式建议。编辑功能适用于本地识别的单步语音填写或追加，要求字段可读且不受保护。只接受一行可见文字，最多 512 个 UTF-16 代码单元，追加时包含原有文字。键入指令、多步计划、模型提议和专门听写沿用各自的确认流程。[查看本机实测](parity.md#语音填写时保留原文)

## 持续聆听时切换窗口

在「持续聆听」中，点击面板顶部的窗口名，也可以单独说出或键入「切换窗口」。如果输入框里有草稿，请先处理。若有操作正在执行，请先停止。打开窗口列表时，麦克风会关闭，待确认的操作会取消。

请手动选择目标窗口。点「切换并聆听」，核实窗口后会沿用原来的语音配置重新收音。点「原窗口 · 继续聆听」可在原窗口重新开始。点「返回」则保持麦克风关闭。旧指令不会继续执行。听写时说的「切换窗口」会作为正文处理。

### 在两个窗口间往返

1. 持续聆听时打开窗口列表，勾选「配对两个窗口」，再选另一个窗口的「切换并聆听」。配对默认关闭，仅勾选不会开启麦克风。
2. 核对面板上的两个窗口标题和进程号。说出或键入 **「切回上一个窗口」**，再说一次即可切回来。往返时保持收音，只改变 AirPilot 的操作目标，应用本身不会被拉到前台。
3. 也可以用一句话指定字段。试说 **「切回上一个窗口，然后高亮备注」**，看到标记后再说「在这里填入 Orchid」，就会沿用新窗口的备注框。在后台模式下，也可以直接说 **「切回上一个窗口，然后在备注填入 Red」**。切回会取消旧审批并清除之前的字段引用。核对新窗口和替换文字后，再点击确认。[查看 Windows 实测](parity.md#一句话切回并操作指定字段)。

若提示**「无法核实页面」**，窗口已经切回。先确认当前标签页，等页面就绪后，直接说**「在备注填入 Blue」**。再次说「切回」会回到另一扇窗口。程序不会自动重试已丢弃的填写请求。

在「预览」中说同一句填写指令，等新窗口的备注框标出后，下一句说 **「改成 Gold」**。原来的 Red 预览会在开口时撤销。点「切换到后台并核对」，确认窗口名、字段和新值，再点「确认执行」。在等待核对或改口还没识别完时解除配对，都会使这次配对填写失效。[查看跨窗改口和转写修正实测](parity.md#跨窗改口和带背景声的指令)

请用可编辑输入框的全名。合并指令支持 80 个字符以内的简短文字，可含汉字、英文字母、数字和空格。要填写含标点的原文、长文本或执行多步操作，先单独切回，再下指令。程序收到完整转写后才在本机核对另一扇窗口。如果字段缺失、重名或受保护，会留在新窗口且不写入。合并指令不会交给规划模型，也不加入指令历史。预览和指引模式只显示拟执行的填写操作。

点配对卡上的「解除配对」，可留在当前窗口继续聆听。停止聆听、重新打开窗口列表或重新收音都会解除配对。窗口关闭、标题变化或同名进程替代时，程序会拒绝切回。配对只认窗口，浏览器标签页可能变化，批准操作前请核对当前页面。

## 复制字段到另一个窗口

**仅源码开发版 · 复制到配对窗口。** 连续聆听时先手动配对。在「后台」选中来源窗口，说出或键入「把代号复制到配对窗口的备注」。程序会在本机核对两个字段。你可以检查后确认一次，也可以说「改填标题」，在原来的 60 秒期限内重新核对并确认。写入后程序会读回结果，聆听仍停在来源窗口。说「另一个窗口」仍需手选。

英文合成测试中，原句里的 “to Notes” 曾被听成 “denotees”。建议使用 “Copy Code into Notes in the paired window”。若出现「编辑转写」，点击只会把听到的原文放回输入框。请核对字段名，改好后再提交。[Windows 实测](parity.md#键入修改语音预览与配对复制)

选中有「代号」字段的来源窗口，在「后台」说出或键入「把代号复制到另一个窗口的备注」。列表会显示窗口标题、进程号和窗口句柄。只有手选目标窗口后，程序才读取它的字段。选窗口不会批准写入。核对来源、目标和替换后的完整内容，再点「确认执行」。

确认前，在持续聆听中说「改填标题」，也可以键入「改到标题」并按 **Enter**。开口即撤销旧审批。程序重新核对同一对窗口后，会请你单独确认新字段。两次审批共用原来的 60 秒，改口不会延长时限。窗口或内容有变化、识别不清或已超时时，请重新发起复制。本机曾将「改到标题」听成「改造标题」，待确认时会拦截这种说法。[查看逐次记录](copy-revision-runs.tsv)。

每次只能替换一个字段。两端都要有唯一的字段名，原值能完整读取，各自不超过 512 个 UTF-16 代码单元。受保护的字段和带隐藏控制字符的来源正文不可复制。字段值只在本机处理，不走剪贴板或规划模型。持续聆听时，写入发出前检测到新语音会停止复制。已经发给应用的写入无法撤回。下一条指令仍在原窗口执行。需要在新窗口继续时，单独说「切换窗口」。

## 直接指定复选框状态

选好目标窗口，切到「后台」。可以键入，也可以持续聆听。用 Edge 打开[离线练习页](../tests/fixtures/lab.html)，在文件地址末尾加上 `?lang=zh`，依次试下面三句。

1. 说「**勾选置顶**」。转写期间可能先标出目标。等整句听清后，核对审批卡的控件名称、窗口和「未勾选 → 已勾选」，点「确认执行」。
2. 再说「**勾选置顶**」。如果仍处在已勾选状态，程序会报告「已勾选，无需操作」，不会再次点击。「选中置顶」也表示要勾选。
3. 说「**取消勾选置顶**」。核对「已勾选 → 未勾选」后重新确认。三句话可共用一次收音。

请单独说一个完整、唯一的复选框名称。控件要完整可见。权限、支付等敏感选项不能操作。「预览」和「指引」只做标注。审批时再次开口会取消旧审批。目标或状态在审批期间改变，原操作会失效。若未能核实结果，请先检查选项的当前状态，程序不会自动重试。

听到「取消」时，程序立即中断当前操作。为区分「取消」与「取消勾选」，普通持续聆听最多再等 3 秒接收本句终稿。只有明确取消勾选某一项才会继续核对。单说「取消」、听不清或另起一句都会停止。说「停止」可直接结束聆听。

需要先批准方向、再边说边点时，用下方的[语音开关](#语音开关)。[查看双语实测](parity.md#持续聆听时直接勾选和取消勾选)

## 语音开关

1. 备好[本机语音模型](local-speech.md)，双击 [Start-Dictation.cmd](../Start-Dictation.cmd)。用 Edge 打开[离线练习页](../tests/fixtures/lab.html)，在本地文件地址末尾加上 `?lang=zh`，从图形练习切换到表单。
2. 选中该窗口，切到「后台」。输入「语音开关 置顶」，也可以在语音菜单选「语音开关」，再从列表选「置顶」。在「预览」或「指引」模式下，先点「切换到后台并核对」。
3. 核对边框、窗口、识别器和勾选方向。如果「置顶」尚未勾选，点「允许语音勾选」，等「可以说话了」再说「勾选这个选项，谢谢」。要反向操作，重新发起并点「允许语音取消勾选」，然后说「取消勾选这个选项」。

**如果可能说到一半改口，请在批准前勾选「等整句听清后再点击」。** 这个选择只对本次生效。整句匹配才会点击，听到「勾选这个选项并保存」就保持原状。听到停止或反向口令仍可提前中止。Windows 系统识别器始终等到整句转写完成。

双语启动器默认可以边说边点。请只批准可以立即生效的操作。「勾选这个选项卡」的前半句已经是有效口令，识别器也可能听错近音词。每次只听一句，最长 20 秒。整句匹配，或连续识别出至少两次完整口令且有新的有声片段时，可以执行。口令含「选项」、“box” 或 “checkbox” 时，连续匹配中首尾两次识别的有声帧结束位置要相隔至少 125 毫秒。静音和重复识别同一段声音不计入，识别结果中途不匹配就重新计数。[本机实测](parity.md#语音开关的近音误识别)中，这项检查拦住了把「选集」听成「选项」的两次误操作。短口令有时会在状态核实前说完。

看到**点击已发出 · 正在核实**，表示程序已发出点击请求。AirPilot 会核对同一个复选框，再重新读取页面，两项都通过后才显示**已核实**。如果复选框在核实时移位，程序会提示你检查结果，不会再次点击。[查看 Windows 实测](parity.md#点击进度和回读)

移动鼠标、按键或点「停止」可以中断。点击前复核发现状态、页面或目标发生变化时会停止。已发出的点击无法撤回。整句与操作不符或结果无法核实时，请自行查看页面，程序不会自动反向操作或重试。

复选框必须完整可见、名称清晰且唯一、状态明确。程序会排除能识别出的条款同意、支付等敏感标签，但无法仅凭名称判断页面会触发的所有后果。语音开关不会改选其他控件、点击保存或把口令交给规划模型。

## 语音滚动

用 Edge 打开下面任一练习页，把浏览器和 AirPilot 面板并排放好，确保滚动区域完整可见。选中该窗口，切到「后台」。

- **整页**　打开[《潮水退去时》](../tests/fixtures/page-scroll.html)，输入「语音滚动页面」。程序会核实当前 Edge 页面能否整页滚动。无法核实时会停止，绝不会改为滚动名为「页面」的内嵌列表。
- **内嵌列表**　打开[《从雪线到海》](../tests/fixtures/voice-scroll.html)，输入「语音滚动项目列表」。也可以在语音菜单选「语音滚动」，或在持续聆听中说「开始语音滚动」。有多个区域时手动选择。名为「页面」的列表会显示为「区域 · 页面」。

在「预览」或「指引」中，先点「切换到后台并核对」。每次开始语音滚动都需单独批准。核对边框、应用和识别器，点「允许语音滚动」开启一段新的收音，等「可以说话了」。

说「向下滚动」或「向上滚动」可连续翻阅。想只滚一次，可照着面板的示例说。位于上半段时提示「请向下滚动一点」，从中点开始提示「请往上滚一点」。两个方向都可以自己选。可说「快一点」「慢一点」「暂停」「继续」。到达顶部或底部后，需要重新说出方向。只说「继续」会停在原处。

检测到新一句的声音时，程序先暂停后续移动。没听清会保持暂停。暂停期间麦克风仍开着，计入 30 秒上限。说「停止」「别动」或连说「停，停」均可退出。也可以点「结束滚动」、移动鼠标、按键或连按两次 Esc。

连续两次识别到一致方向时，程序可在说完前先移动半屏。临时转写可能听错。已发给系统的滚动无法撤回，可能在暂停或停止后才生效。滚动可能触发网页加载。换页、区域改变或外部滚动都可能结束本次授权。此模式只通过应用提供的无障碍接口滚动，不点击、不输入、不截图，也不会将滚动口令交给规划模型或写入指令历史。

刚听到「请向上」或英文 “Please, scroll” 时，程序可提前核对已批准的整页。这些片段都不算方向确认。使用本机语音启动器时，第二次识别必须包含新的有声音频。只增加静音不能确认滚动。临时转写为空或识别失败会打断方向判断，撤销尚未派发的试滚。

[本机 Edge 合成语音实测](parity.md#短口令的滚动时机)中，英文 “Scroll up” 只有 750 毫秒，程序已能在说完前核实首次移动，部分轮次仍有延迟。口音、页面和电脑负载都会影响速度。只想移动一次时，可说「请往上滚一点」。看不清是否生效时，先说「暂停」或「停止」，再决定是否重试。

## 实时听写一句

本机双语和单语 SenseVoice 模式可在第 6 秒后继续听写草稿。最长预览前 12 秒，之后等整句转写。若识别器仅增删已写文字中间的逗号，草稿会暂停。后续连续三次逐字匹配原文并且有共同的新内容，才会继续写入。已写文字中的词发生变化时，直接等终稿。[查看长句实测](parity.md#长句听写)。

1. 双击 [Start-Dictation.cmd](../Start-Dictation.cmd) 使用 CPU 双语模式，或用 [Start-AirPilot.cmd](../Start-AirPilot.cmd) 同时开启本机视觉模型。选择练习便笺，保持「备注」为空。把模式切到「后台」。可以在语音菜单中选「实时听写到空白字段」，也可以输入或在持续聆听时说「听写到备注」。预览或指引中先选「切换到后台并核对」。
2. 核对字段标注、应用和识别器，点「允许听写一句」。看到「可以说话了」再说「明天上午我们一起讨论新的项目计划和下周的工作安排」。如果从持续聆听发起，授权后会结束原来的指令会话，用独立录音接收一句正文。听写结束后麦克风关闭。
3. 面板显示临时转写。相邻两次识别开头一致的部分可先写入。收音结束后，尚未发出的草稿会跳过。已经发出的草稿要先读回核对，才能用整句修正。字段被手动改过或读回不符时，听写会停止。短句可能只写一次。
4. 「点击保存」会作为正文写入，不会触发按钮。停止、取消等口令保留。完成后输入「改成周一例会」会重新请求批准。

目标应用可读取每一版草稿，也可能自动保存或触发响应。**一句话可能触发多次编辑。** 本机一段 5.4 秒的中文合成语音在 Edge 里写入了 13 次草稿和 1 次终稿。请仅在能接受临时内容的普通空白字段使用，不要在付款、密码或其他私密页面使用。

对带独立图形进程的 Edge 页面，AirPilot 会在开始录音前和每次写入前核实浏览器的辅助功能接口。无法核实时会停止。移动鼠标、按键或点「停止听写」也会停止后续写入，已写文字保留。已发出的系统调用可能在停止后才完成。写入结果不明时不会自动重试，请先检查字段。

只支持可见且有唯一名称的空白字段，正文限一行、最多 512 个 UTF-16 单元。授权最长 35 秒。本机模型通常在约 650 毫秒静音或连续说话达 25 秒时结束一句。停顿较长会提前结束。中文使用 SenseVoice，英文由 SenseVoice 提供片段，Whisper Base.en 核对整句。可用的系统识别器也可选择。听写不调用规划模型，不截屏，不把正文加入指令历史。会话内保留上次核实的正文供改口，后续另行批准的模型请求仍可能包含目标字段当前值。[测试记录与计时](parity.md#实时听写与中途接管)。

## 分两句听写

在「后台」选中带空白备注框的窗口。键入「听写两句到备注」，或在持续聆听中说出这句指令。也可以从语音菜单选择「分两句听写到空白字段」并选字段。核对字段名和识别器，点「允许听写两句」。原来的单句授权只收一次音。

1. 看到「第 1 句 · 可以说话了」再说第一句。
2. **确认卡写着「两句之间麦克风保持开启」时**，停顿约 0.8 秒就可以继续。本机双语和独立 SenseVoice 启动器可在核验第一句时接收第二句。本机模型通常以约 650 毫秒静音断句。停顿太短会把两句合在一起，句中长停顿则可能提前用完两句。
3. **确认卡提示会重新收音时**，请等「第 2 句 · 可以说话了」再继续。Windows 语音识别器等配置会在第一句核对后重新收音，间隙里说的话可能丢失。

程序先读回第一句，再复核原字段，两次都通过后才能写第二句。第二句的每次编辑都保留已核对的第一句。中文连续书写，英文通常用一个空格连接，不自动补句号。第二句断句后即结束收音，随后仍可能需要等待全文核验。

两句共用 35 秒，合并后最多 512 个 UTF-16 码元。持续收音会合并相邻的草稿更新，目标应用仍可能多次响应或自动保存。说「停止听写」、移动鼠标、按键或点「停止听写」都可中止。口令没被识别时请用按钮。已发出的编辑会保留，如果中断、字段被手动改动或核对失败，请检查字段内容。[查看 Windows 实测](parity.md#两句听写)

## 跟着标注继续说

先说「高亮备注」或「标题输入框在哪里」。等标注和「正在跟随」出现，再说「这里的内容是什么」「在这里填入周五」或「再标一下」。按钮可以说「点击它」，复选框可以说「切换它」。两句之间留出停顿，也可以随时改用键盘。持续聆听期间不会朗读结果。

如果只想填写或追加一个字段，看到「聆听中」的框已圈住备注，就可以接着说「在这里填入周五」或「在这里追加周五」。识别器要能分出两句话，第一句必须准确说出字段名。程序会核实字段仍然可见、位置和值都没变，再请你单独确认内容。若开口时还没画出框，请重新说出字段名。读取、点击和切换仍要等到「正在跟随」出现。

看到「正在对齐标注…」时，请等轮廓显示后再继续。两秒内仍未对齐，标注会撤下。等窗口停止移动或缩放后，再说一次控件名。

每次标注最多跟随 20 秒。点「结束跟随」可提前撤下。标注会跟随同一控件移动，确认卡仍只对核对时的位置有效。切换页面或遮住目标可能结束跟随。检测到字段改值后，即使恢复原值，也要重新标注。抽查间隔内发生并恢复的变化可能漏检。

指代标注的操作只在本机解析，不交给规划模型，也不存入命令历史。指引和预览只给出建议。点「切换到后台并核对」后，还需单独确认才能写入、点击或切换。

## 追问图中目标的位置

以本机视觉配置启动，选择 Edge 窗口，切到预览或指引。在[练习页](../tests/fixtures/lab.html)说「跟随绿色三角形」。分别核准临时截取与本机模型访问，等倒计时出现后点「连续交换」。问「它移动了吗？」或「它现在在哪里？」。持续聆听时，面板会等整句转写完成，再取一帧核实。说「停止跟踪」可结束图片采样。要同时结束聆听，点「结束聆听」。

## 在确认前改口

切到「后台」并开启持续聆听。键入「在标题填入 Old，然后点击保存」，按 Enter。确认卡出现时直接说「改成 Gold」。检测到开口时，旧按钮会立即失效。若窗口与字段仍匹配，只会重新请求批准修改标题，后续保存会取消。

两句的识别过程重叠时，以后开口的那句为准。漏听、字段身份不明确、上一步可能已经执行时，请再次说出字段名。输入新命令并按 Enter 可使先前未返回的转写失效。停止词仍会生效。环境噪声也可能中断等待确认的操作，嘈杂环境可使用按住说话。已经发给目标应用的操作无法通过改口撤回。

在[前台连续执行](parity.md#前台连续执行)期间，持续聆听检测到新语音就会请求中断，无需等待整句识别或面板刷新。如果没有检测到开口，请移动鼠标或按键停止。再次发送指令前，先核对字段中已输入的内容。

## 后台连续执行时改口

在「后台」开启持续聆听，输入「在标题填入周一，然后点击保存」，选择「执行全部 2 步」。保存按钮旁和面板上会出现 3 秒倒计时。想改标题时，可以在点击前说「改成周五」。只要已核实上一步写入，读取下一步窗口信息期间也能接上改口。原来的保存步骤会取消。单独核对新标题后再确认，拒绝修改则保留「周一」。

倒计时只用于持续聆听下后台整组任务的最后一次按钮点击。标注消失或复查发现表单变化时，会停止点击。其他步骤之间仍停顿约 650 毫秒。检测开口需要时间，已经发出的点击无法撤回。如果保存前必须由你核对，请选「确认执行」，只批准第一步。字段发生过变化时，请重新说出字段名并检查当前值。

## 查找列表中的输入框

0.3.0-dev 支持在列表中定位屏幕外的输入框。用 Edge 从本地仓库打开[长表单练习](../tests/fixtures/delivery.html)。练习页离线运行，刷新即可重来。请只用示例文字。

1. 在 AirPilot 选择这个 Edge 窗口，切到「后台」。点示例里的「找字段」可直接替换字段名。也可以开启持续聆听，说「滚动列表，找到送货备注」。
2. 核对窗口、列表、分组和字段名。本例的分组是「送货安排」。确认只允许这一次滚动。已经可见的字段会直接标出。预览和指引模式不会滚动列表。
3. 趁标注还在，说「在这里填入周五」，或输入「在这里填入 Blue」，核对后单独批准写入。练习页用 Blue 显示完成提示。标注在 20 秒后结束，届时请重新定位。

程序仅在本机比对屏外输入框的名称，不读取隐藏值。首次验证可见时的值会成为下一条指令的核对依据。覆盖已有内容前请先确认原文。输入框需要名称唯一、可编辑，位于具名的滚动列表中。列表中的字段可以分组。如果外层也能滚动，内层列表的可视区域必须完整显示。列表被遮挡、虚拟列表未向 Windows 提供目标控件或字段受保护时，可能无法定位。

读回核实后，可以再试「改成 Green」，每次修改都需另行确认。如果分组改变或字段移动，请重新定位。若提示指令已发出、结果未核实，请先查看实际内容再决定是否重试。[查看实测与限制](parity.md#分组表单和内外两层滚动区)

## 回答澄清问题

出现同名控件时，按画面上的编号说「选第二个」或「第 2 项」。两个控件左右并排时还可以说「选右侧那个」。面板左侧的数字代表本次候选顺序，`#` 后面是控件编号。

在 0.3.0-dev 中，编号和候选列表一起显示，最长一分钟。请保持所有编号控件可见。窗口发生变化、编号消失或任意一项被检测到遮挡时，请移开遮挡并重新发出指令。开口回答时，旧按钮会撤下。如果回答期间检测到遮挡，即使识别结束前已经移开遮挡，这次选择也会失效。

选定后，核对确认卡上的序号，再单独批准。确认沿用最初一分钟的期限。执行前还会复查整组控件。[查看 Windows 实测](parity.md#同名控件的编号与遮挡)

如果持续聆听时提示复制方向不明，可以说「从正文到备注」，英文用 “From Body to Notes”。两端字段必须重新说清。选择来源窗口后再核对完整结果。也可以依次手选目的字段、来源窗口和来源字段。详见[实测记录](parity.md#编号选择和复制方向)。

## 真人逐句验收

先退出正在运行的 AirPilot 和本机语音服务。在已准备[双语模型](local-speech.md#双语快捷切换)的源码目录运行以下命令。脚本只启动本轮需要的本地识别服务，核对缓存及监听进程，关窗后汇总成绩并退出服务。

```powershell
.\tests\MicTrial.ps1 -Manual -Language both -Mode Both
```

中文、英文各 20 句，每种模式单独统计。可用 `-Language zh` 或 `-Language en` 单测一种语言，用 `-Mode Hold` 或 `-Mode Continuous` 单测一种模式。按住按钮说话，松开结束。持续模式需逐句点击开始，第一个分段结束后关闭麦克风。每次最多采音 12 秒，等待终稿最多 20 秒。按 Esc、失焦或关窗会取消本次尝试。

- 逐字匹配比较识别器规范化后的完整文本，保留大小写与标点差异。候选动作匹配核对操作、目标、滚动量和写入值，只在模拟字段中解析。原音与识别文本不写入报告，不操作其他应用。
- 延迟从松开按钮或检测到分段结束起算，到收到终稿为止。跳过、取消、未测单列，不计入已测分母。识别拒绝、错误和超时计入已测。持续模式的单句得分无法证明长时间连续对话稳定。
- 不加参数只显示说明。`.\tests\MicTrial.ps1 -SelfTest` 在内存中检查评分和超时边界。`.\tests\MicTrial.ps1 -Synthetic` 用合成的「点击保存」和 “Click Save” 各自跑两种模式。两项检查都不开麦、不播放声音。本机合成回放 4/4，真人结果待测。
