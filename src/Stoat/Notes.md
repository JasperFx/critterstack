# Notes

## General

* Let's do a review about how the plans are stored. I like the YAML import/export, but would rather store in the database
* It would be nice to have a formatted viewer for the "plan" as YAML
* 

## Ready

* Needs some way to open up the external link for any GitHub issues or pull requests that need reviews
* We need to discuss how the "SLICE" model works prior to the demo of Event Modeling next week
* Let's discuss how this could feed a "Ralph" loop for an agent to run/schedule/launch the ready work
* Is there a AI tool agnostic way to launch new agents to take on work, or can we really only communicate with existing agents?

## Plans

* I would like some tagging of what repositories are impacted. Maybe we could have a pill that shows the active number of items for a repository. #/# [repository name] where
  we show the number of items done and total for the plan
* Order plans by the most recently active. I would like this to have some running indication of activity too. Maybe just a spinner by repository? Or a specific spinner for non-repository specific actions.
* Nice if we can link to any agents that are actively working on the plan, and an indication of whether agents are active or not


## Memories?

It would be nice to have a screen that allows users to search, preview, and even edit/delete the memories. 

## Repository Screen

I'd like to have a screen that simply shows where work stands in different lanes with a lane for each repository. I would like
to see:

* What agents are active, and doing what
* What issues or nuget publishing steps for what plans are tagged to that repository
* Show some indication of what issues are currently being worked on

## Runs

This information needs to be much, much tighter in display. I think that exporting the test runs is going to be so rare, that the export
functions need to just be in a context menu and not take up so much vertical space. We also want to limit how many test runs we display
to a default that can be changed. I would also like the test runs to be tagged by the repository, and the test runs also visible in the
agent view and repository views as well.
