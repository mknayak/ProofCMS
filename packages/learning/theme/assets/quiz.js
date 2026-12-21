// Checks a quiz page's answers with ProofCMS, which holds the right answers: marks right and wrong options, shows each question's
// explanation and the score. Without this script the form still posts and ProofCMS answers with a page of results.
(function () {
  var form = document.querySelector("form[data-quiz]");
  if (!form) return;
  var questions = form.querySelectorAll("fieldset.quiz-question");
  var score = form.querySelector(".quiz-score");
  var button = form.querySelector("button[type=submit]");

  function clear() {
    questions.forEach(function (q) {
      q.classList.remove("quiz-right", "quiz-wrong", "quiz-unanswered");
      q.querySelectorAll("label").forEach(function (l) { l.classList.remove("quiz-answer", "quiz-picked"); });
      var why = q.querySelector(".quiz-explanation");
      if (why) { why.hidden = true; why.textContent = ""; }
    });
    if (score) score.textContent = "";
  }

  function show(result) {
    (result.marks || []).forEach(function (m) {
      var q = form.querySelector('fieldset[data-question="' + m.number + '"]');
      if (!q) return;
      q.querySelectorAll("input").forEach(function (input) {
        if (Number(input.value) === m.answer) input.parentElement.classList.add("quiz-answer");
        if (input.checked) input.parentElement.classList.add("quiz-picked");
      });
      q.classList.add(m.picked === null || m.picked === undefined ? "quiz-unanswered" : m.correct ? "quiz-right" : "quiz-wrong");
      var why = q.querySelector(".quiz-explanation");
      if (why && m.explanation) { why.textContent = m.explanation; why.hidden = false; }
    });
    if (score) { score.textContent = result.message || ""; score.scrollIntoView({ block: "nearest" }); }
  }

  form.addEventListener("submit", function (e) {
    e.preventDefault();
    clear();
    if (button) button.disabled = true;
    if (score) score.textContent = "Checking…";
    fetch(form.action, {
      method: "POST",
      headers: { Accept: "application/json" },
      body: new URLSearchParams(new FormData(form)),
    })
      .then(function (r) { return r.json().catch(function () { return { message: "Your answers couldn't be checked. Try again." }; }); })
      .then(show)
      .catch(function () { if (score) score.textContent = "Your answers couldn't be checked. Check your connection and try again."; })
      .then(function () { if (button) button.disabled = false; });
  });

  form.addEventListener("reset", function () { clear(); });
})();
