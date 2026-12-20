# IELTS Practice

A full IELTS Academic practice platform: all four sections of the exam in the real test format and timing, with AI examiners that grade Writing and run a live, spoken Speaking test.

The interface is in Turkish (built for Turkish IELTS candidates); all exam content is in English, as in the real test.

![Home page](docs/screenshots/home.png)

## Features

**The exam, as it really is**
- **Reading:** 3 passages, 40 questions, 60 minutes, passage and questions side by side as in the computer-delivered test. All common question types: True/False/Not Given, Yes/No/Not Given, matching headings, matching information, multiple choice, sentence, summary and short-answer completion.
- **Listening:** 4 parts, 40 questions. The recording plays once and cannot be paused or rewound; the question set follows the part that is playing; two minutes of checking time at the end.
- **Writing:** Task 1 with rendered charts (bar, line, pie, table) and Task 2 covering all five essay types, with a live word count.
- **Speaking:** a real-time voice conversation with an AI examiner through Part 1, the Part 2 cue card (one minute of preparation, two minutes of speaking) and Part 3.
- **Full mock test:** Listening → Reading → Writing → Speaking in exam-day order, with an overall band score.
- **Resume where you left off:** answers, highlights and the audio position are saved continuously (in the browser and on the server), and survive a closed tab or a lost connection.
- **Highlighting and notes** on passages and questions, as in the real test.

**AI assessment**
- Writing and Speaking are scored on the four official criteria, each with a band and an explanation, plus a summary, strengths, concrete improvements and corrected sentences.
- The Writing grader is **calibrated against official IELTS sample scripts** with published examiner bands (see [below](#calibrating-the-writing-grader)).

**Studying between tests**
- **Progress dashboard:** band history per section, an estimated overall band and a target band.
- **Digital coach:** an AI-generated study plan based on the student's weakest areas.
- **Vocabulary notebook:** select a word while reading or listening to save it with its context; AI fills in meaning, part of speech and an example; review with spaced-repetition flashcards (Leitner boxes).

**Everything else**
- Accounts with lockout after repeated failed logins, password rules and password reset by email; optional Google sign-in.
- Responsive on phones and tablets; light and dark themes.
- 5 complete, original tests for each section (no copyrighted material); the Listening audio is generated locally with an open-source text-to-speech model.

## Screenshots

| Reading test | Result |
|---|---|
| ![Reading test](docs/screenshots/reading-test.png) | ![Reading result](docs/screenshots/reading-result.png) |

| Writing Task 1 | On a phone |
|---|---|
| ![Writing Task 1](docs/screenshots/writing-task1.png) | <img src="docs/screenshots/reading-mobile.png" alt="Reading test on a phone" width="260" /> |

## Tech stack

- **ASP.NET Core 8 MVC** (C#, Razor views), **Entity Framework Core** with **SQL Server**
- **ASP.NET Core Identity** for accounts (optional Google OAuth)
- **OpenAI API:** the Responses API with strict JSON schemas for grading, the coach and vocabulary; the **Realtime API over WebRTC** for the spoken examiner
- Vanilla **JavaScript** and CSS: no front-end framework, no CSS framework
- **Kokoro TTS** (ONNX, run locally from Python) for the Listening recordings

## Design notes

**Exam content as data.** Every test is a JSON file in `SeedData/`, imported into the database at startup. Each file is validated before import: question counts per group, answers that exist among the options, and in Listening, that every question is tagged in the audio script. Adding a test means adding a file.

**Grading runs in the background.** Submitting Writing or Speaking puts a job on an in-process queue (`System.Threading.Channels`) consumed by a hosted service. The result page loads immediately and polls for the scores; failed gradings are retried with backoff and can be retried by the user.

**A deterministic Speaking examiner.** Letting the realtime model run the exam on its own proved unreliable: it drifted from the script, praised the candidate and occasionally read function calls aloud. Instead, the browser drives the whole test (timing, parts, follow-up questions, cutting long answers off) and the model only voices one examiner line at a time. The OpenAI key never reaches the browser: the server issues a short-lived session token for each test.

**Answer keys stay on the server.** Correct answers are never sent to the page while a test is in progress, and the seed files sit outside `wwwroot`.

**Calibrating the Writing grader.** `WritingGrader` rates each criterion on whole bands against condensed versions of the official public band descriptors, plus rules taken from examiner comments on official sample scripts (for example: no overview in Task 1 caps Task Achievement; words copied from the question earn no credit and are counted in code). A small harness compares the grader with scripts whose examiner bands are known:

```bash
dotnet run -- --calibrate-writing <folder-with-sample-json-files>
```

On four official sample scripts, this reduced the mean absolute error from **0.50 to 0.25–0.38 bands** across repeated runs, with no systematic bias towards harsh or generous marking. Four scripts is a small sample, so this is a sanity check rather than a validation. The sample scripts themselves are not included in this repository, because they are copyrighted.

## Running it locally

**Requirements:** .NET 10 SDK and SQL Server LocalDB (included with Visual Studio).

```bash
git clone https://github.com/OguzhanKapanci/IELTS_Project.git
cd IELTS_Project

# Required for Writing/Speaking grading, the coach and vocabulary meanings
dotnet user-secrets set "OpenAI:ApiKey" "sk-..."

# Optional: password-reset emails (a Gmail address and an app password).
# Without them, the reset link is written to the console instead.
dotnet user-secrets set "Email:SmtpUser" "you@gmail.com"
dotnet user-secrets set "Email:SmtpPassword" "your-app-password"

# Optional: Google sign-in
dotnet user-secrets set "Authentication:Google:ClientId" "..."
dotnet user-secrets set "Authentication:Google:ClientSecret" "..."

dotnet run
```

The database is created and migrated, and all tests are imported, on first start. Model names and reasoning effort can be changed in `appsettings.json` under `OpenAI`.

**Regenerating the Listening audio** (only needed after editing a Listening script): set up a Python environment in `tools/tts/.venv` with `kokoro-onnx` and `soundfile`, download the Kokoro v1.0 model files into `tools/tts/models/`, then run:

```bash
tools/tts/.venv/Scripts/python tools/tts/generate_listening.py
```

## Project structure

```
Controllers/   one controller per section, plus mock test, progress, vocabulary and accounts
Services/      grading, OpenAI client, background queue, content import, band scoring, email
Models/        EF Core entities and account view models
ViewModels/    view models for exams, results, progress and vocabulary
Views/         Razor views (shared exam layout under Views/Shared/Exam)
wwwroot/       CSS, JavaScript (exam engine, audio player, Speaking client) and Listening audio
SeedData/      tests as JSON (answer keys live here, outside wwwroot)
tools/tts/     Listening audio generator
```

## License

Copyright © 2026 Oğuzhan Kapanci. All rights reserved. The source code is published for viewing and evaluation; reuse of the code or the test content requires permission.
