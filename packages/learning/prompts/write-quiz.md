---
title: Write a quiz for a post
roles: author
starter: true
sort: 5
---
Write a quiz for the post {post}.

Read the post with search_content and get_item first, and write questions only about what it teaches. Build the quiz as a Quiz page:
- URL: the post's URL with /quiz after it, unless I give another.
- Fields: a summary of one or two sentences, the post it tests, and the post's series if it has one.
- Questions: {count} questions (10 if I don't say), each with four options, exactly one right, and a one- or two-sentence explanation of why. Set correct_index to the right option's place, counting from 0, and vary where the right answer falls. Don't ask the same question twice, and don't ask about anything the post doesn't cover.

Show me the questions with the right answers marked first, and create the page only after I agree. Then, if the post's BlogPost has a quiz field, set it to the new Quiz page in a new draft of the post. Send me both preview links.
