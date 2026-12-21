---
title: Generate a quiz from a post
roles: author
starter: true
sort: 10
---
Write a quiz for the post {post}, with {count} questions.

Read the post with search_content and open_page. Each question has four answers and exactly one correct answer, and the correct answer must be stated in the post: for each question, quote the sentence from the post that backs it. Mix recall and understanding, and leave out anything the post only mentions in passing.

If the site has a Quiz schema (list_schemas), show me the quiz in its fields and create it as a draft linked to the post only after I agree. If it doesn't, show me the questions as a list and stop.
