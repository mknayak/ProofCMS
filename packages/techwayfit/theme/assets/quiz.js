// Marks a quiz page's answers when the reader checks them: right and wrong options, each question's explanation, and the score.
(function () {
  var form = document.querySelector("form[data-quiz]");
  if (!form) return;
  var questions = form.querySelectorAll("fieldset.twf-question");
  var score = form.querySelector(".twf-score");

  function clear() {
    questions.forEach(function (q) {
      q.classList.remove("twf-right", "twf-wrong", "twf-unanswered");
      q.querySelectorAll("label").forEach(function (l) { l.classList.remove("twf-answer", "twf-picked"); });
      var why = q.querySelector(".twf-explanation");
      if (why) why.hidden = true;
    });
    if (score) score.textContent = "";
  }

  form.addEventListener("submit", function (e) {
    e.preventDefault();
    clear();
    var right = 0;
    questions.forEach(function (q) {
      var correct = q.getAttribute("data-correct");
      var picked = q.querySelector("input:checked");
      q.querySelectorAll("input").forEach(function (input) {
        if (input.value === correct) input.parentElement.classList.add("twf-answer");
      });
      if (!picked) q.classList.add("twf-unanswered");
      else {
        picked.parentElement.classList.add("twf-picked");
        if (picked.value === correct) { right++; q.classList.add("twf-right"); }
        else q.classList.add("twf-wrong");
      }
      var why = q.querySelector(".twf-explanation");
      if (why) why.hidden = false;
    });
    if (score) score.textContent = "You got " + right + " of " + questions.length + " right.";
    if (score) score.scrollIntoView({ block: "nearest" });
  });

  form.addEventListener("reset", function () { clear(); });
})();
